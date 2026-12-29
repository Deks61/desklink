using System.Net.NetworkInformation;
using DeskLink.Core;
using DeskLink.Network;
using DeskLink.Security;
using DeskLink.Server;

namespace DeskLink.Service;

internal sealed class ServiceRunner : IDisposable
{
    private readonly ConfigStore _configStore;
    private readonly AuthService _authService;
    private readonly FileShareService _fileShareService;
    private readonly SessionAgentDesktopBridge _desktopBridge;
    private readonly WebHostRunner _webHost;
    private readonly TunnelManager _tunnelManager;
    private readonly ServiceControlPipeServer _controlPipe;
    private readonly CancellationTokenSource _cts = new();

    private string? _lastNotifiedPublicUrl;
    private bool _sentLanStartupNotification;
    private bool _userStoppedTunnel;
    private Task? _tunnelLoopTask;
    private bool _disposed;

    public ServiceRunner()
    {
        string cfgPath = AppConfig.GetProgramDataConfigPath();
        _configStore = new ConfigStore(cfgPath);
        _authService = new AuthService(_configStore);
        _fileShareService = new FileShareService(() => _configStore.GetSnapshot().SharedDirectory);
        _desktopBridge = new SessionAgentDesktopBridge();
        _tunnelManager = new TunnelManager();
        _webHost = new WebHostRunner(_configStore, _authService, _fileShareService, _desktopBridge);
        _controlPipe = new ServiceControlPipeServer(
            _configStore,
            _authService,
            _tunnelManager,
            _desktopBridge.GetDesktopState,
            StartTunnelFromUi,
            StopTunnelFromUi);

        _tunnelManager.StateChanged += OnTunnelStateChanged;
    }

    public async Task StartAsync()
    {
        var cfg = _configStore.GetSnapshot();
        ServiceLog.Info($"Starting WebHost on port {cfg.Port} (config: {_configStore.ConfigPath})");
        await _webHost.StartAsync(cfg.Port, _cts.Token, enableDiscovery: true);
        _controlPipe.Start();
        _tunnelLoopTask = Task.Run(() => TunnelAndTelegramLoopAsync(_cts.Token), _cts.Token);
    }

    public void NotifySessionChanged(uint eventType = 0)
    {
        string name = eventType switch
        {
            1 => "WTS_CONSOLE_CONNECT",
            2 => "WTS_CONSOLE_DISCONNECT",
            5 => "WTS_SESSION_LOGON",
            6 => "WTS_SESSION_LOGOFF",
            7 => "WTS_SESSION_LOCK",
            8 => "WTS_SESSION_UNLOCK",
            _ => $"event={eventType}"
        };
        ServiceLog.Info($"Console session change: {name} ({eventType}).");
        _desktopBridge.NotifySessionChanged();
    }

    public void NotifyPowerResume()
    {
        ServiceLog.Info("Power resume event received — will recheck tunnel.");
        _lastNotifiedPublicUrl = null;
        if (!_userStoppedTunnel && _configStore.GetSnapshot().AutoStartTunnel)
        {
            _ = _tunnelManager.StartAsync(_configStore.GetSnapshot().TunnelProvider, _configStore.GetSnapshot().Port, _cts.Token);
        }
    }

    private void StartTunnelFromUi(string provider)
    {
        _userStoppedTunnel = false;
        _configStore.Update(c => c.TunnelProvider = provider == "cloudflared" ? "cloudflared" : "localhost.run");
        _lastNotifiedPublicUrl = null;
        int port = _configStore.GetSnapshot().Port;
        _ = _tunnelManager.StartAsync(provider, port, _cts.Token);
    }

    private void StopTunnelFromUi()
    {
        _userStoppedTunnel = true;
        _tunnelManager.Stop();
    }

    private void OnTunnelStateChanged()
    {
        if (_tunnelManager.Status != TunnelStatus.Running)
            return;

        string? url = _tunnelManager.PublicUrl;
        if (string.IsNullOrWhiteSpace(url)
            || string.Equals(url, _lastNotifiedPublicUrl, StringComparison.OrdinalIgnoreCase))
            return;

        bool isReconnect = _lastNotifiedPublicUrl is not null;
        _lastNotifiedPublicUrl = url;
        ServiceLog.Info($"Tunnel running: {url}");

        var cfg = _configStore.GetSnapshot();
        if (cfg.TelegramNotifyOnStart)
        {
            _ = SendTelegramStartupAsync(cfg, url, isReconnect);
        }
    }

    private async Task TunnelAndTelegramLoopAsync(CancellationToken ct)
    {
        // Wait briefly for network interface to come up after PC boot.
        for (int i = 0; i < 30 && !ct.IsCancellationRequested; i++)
        {
            if (HasActiveNetwork())
                break;
            await Task.Delay(2000, ct).ConfigureAwait(false);
        }

        int backoffSeconds = 5;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var cfg = _configStore.GetSnapshot();
                if (cfg.AutoStartTunnel && !_userStoppedTunnel)
                {
                    if (_tunnelManager.Status is TunnelStatus.Stopped or TunnelStatus.Error)
                    {
                        ServiceLog.Info($"Auto-starting tunnel ({cfg.TunnelProvider})...");
                        await _tunnelManager.StartAsync(cfg.TunnelProvider, cfg.Port, ct).ConfigureAwait(false);
                        await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), ct).ConfigureAwait(false);
                        backoffSeconds = Math.Min(backoffSeconds * 2, 30);
                        continue;
                    }
                    backoffSeconds = 5;
                }
                else if (cfg.TelegramNotifyOnStart && !_sentLanStartupNotification)
                {
                    _sentLanStartupNotification = true;
                    await SendTelegramStartupAsync(cfg, publicUrl: null, isReconnect: false).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                ServiceLog.Error("Tunnel watchdog loop error", ex);
            }

            await Task.Delay(3000, ct).ConfigureAwait(false);
        }
    }

    private async Task SendTelegramStartupAsync(AppConfig cfg, string? publicUrl, bool isReconnect)
    {
        try
        {
            var lanUrls = NetworkDiscovery.GetEndpoints(cfg.Port)
                .Select(e => e.Url)
                .Take(3)
                .ToArray();

            string? quickLoginUrl = null;
            if (cfg.TelegramIncludeQuickLogin && !string.IsNullOrWhiteSpace(publicUrl))
            {
                string pairToken = _authService.GeneratePairingToken(TimeSpan.FromHours(12));
                quickLoginUrl = $"{publicUrl.TrimEnd('/')}/pair?token={Uri.EscapeDataString(pairToken)}";
            }

            string desktopState = _desktopBridge.GetDesktopState();
            var res = await TelegramNotifier.SendStartupNotificationAsync(
                cfg,
                Environment.MachineName,
                publicUrl,
                lanUrls,
                quickLoginUrl,
                desktopState,
                isReconnect,
                _cts.Token);

            ServiceLog.Info($"Telegram notify: ok={res.Ok} ({res.Message})");
        }
        catch (Exception ex)
        {
            ServiceLog.Error("Telegram notification failed", ex);
        }
    }

    private static bool HasActiveNetwork()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Any(ni =>
                ni.OperationalStatus == OperationalStatus.Up
                && ni.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel));
        }
        catch
        {
            return true;
        }
    }

    public async Task StopAsync()
    {
        _cts.Cancel();
        _tunnelManager.Stop();

        if (_tunnelLoopTask is not null)
        {
            try { await _tunnelLoopTask.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        }

        await _controlPipe.DisposeAsync();
        await _webHost.StopAsync();
        _desktopBridge.Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _tunnelManager.StateChanged -= OnTunnelStateChanged;
        _tunnelManager.Dispose();
        _desktopBridge.Dispose();
        _cts.Dispose();
    }
}
