using DeskLink.Core;
using DeskLink.Network;
using DeskLink.Security;
using DeskLink.Server;
using DeskLink.Service;

namespace DeskLink.UI;

public interface IDeskLinkController : IDisposable
{
    bool IsServiceMode { get; }
    int Port { get; }
    string ConfigPath { get; }
    bool IsPaused { get; }
    string CurrentPin { get; }
    TunnelStatus TunnelStatus { get; }
    string TunnelProvider { get; }
    string? PublicUrl { get; }
    string? TunnelError { get; }
    string DesktopState { get; }

    event Action? StateChanged;

    AppConfig GetConfigSnapshot();
    AppConfig UpdateConfig(Action<AppConfig> mutator);
    string RegeneratePin();
    string GeneratePairingToken();
    void SetPaused(bool paused);
    IReadOnlyList<DeviceSession> GetActiveSessions();
    bool RevokeSessionById(string id);
    void RevokeAllSessions();
    Task StartTunnelAsync(string provider);
    void StopTunnel();
    Task<(bool Ok, string? ChatId, string Message)> DetectTelegramChatAsync(string token);
    Task<(bool Ok, string Message)> TestTelegramAsync(string token, string chatId);
    Task StopLocalServerAsync();
    void Refresh();
}

internal sealed class LocalDeskLinkController : IDeskLinkController
{
    private readonly ConfigStore _configStore;
    private readonly AuthService _authService;
    private readonly TunnelManager _tunnelManager;
    private readonly WebHostRunner _webHost;
    private bool _disposed;

    public LocalDeskLinkController(
        ConfigStore configStore,
        AuthService authService,
        TunnelManager tunnelManager,
        WebHostRunner webHost)
    {
        _configStore = configStore;
        _authService = authService;
        _tunnelManager = tunnelManager;
        _webHost = webHost;
        Port = webHost.Port;

        _authService.StateChanged += RaiseStateChanged;
        _tunnelManager.StateChanged += RaiseStateChanged;
    }

    public bool IsServiceMode => false;
    public int Port { get; }
    public string ConfigPath => _configStore.ConfigPath;
    public bool IsPaused => _authService.IsPaused;
    public string CurrentPin => _authService.CurrentPin;
    public TunnelStatus TunnelStatus => _tunnelManager.Status;
    public string TunnelProvider => _tunnelManager.Provider;
    public string? PublicUrl => _tunnelManager.PublicUrl;
    public string? TunnelError => _tunnelManager.LastError;
    public string DesktopState => "default";

    public event Action? StateChanged;

    public AppConfig GetConfigSnapshot() => _configStore.GetSnapshot();
    public AppConfig UpdateConfig(Action<AppConfig> mutator)
    {
        var updated = _configStore.Update(mutator);
        RaiseStateChanged();
        return updated;
    }

    public string RegeneratePin() => _authService.RegeneratePin();
    public string GeneratePairingToken() => _authService.GeneratePairingToken();
    public void SetPaused(bool paused) => _authService.SetPaused(paused);
    public IReadOnlyList<DeviceSession> GetActiveSessions() => _authService.GetActiveSessions();
    public bool RevokeSessionById(string id) => _authService.RevokeSessionById(id);
    public void RevokeAllSessions() => _authService.RevokeAllSessions();
    public Task StartTunnelAsync(string provider) => _tunnelManager.StartAsync(provider, Port);
    public void StopTunnel() => _tunnelManager.Stop();

    public Task<(bool Ok, string? ChatId, string Message)> DetectTelegramChatAsync(string token) =>
        TelegramNotifier.DetectLatestChatIdAsync(token);

    public Task<(bool Ok, string Message)> TestTelegramAsync(string token, string chatId) =>
        TelegramNotifier.SendTestMessageAsync(token, chatId, Environment.MachineName);

    public Task StopLocalServerAsync()
    {
        _tunnelManager.Stop();
        return _webHost.StopAsync();
    }

    public void Refresh() => RaiseStateChanged();

    private void RaiseStateChanged() => StateChanged?.Invoke();

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _authService.StateChanged -= RaiseStateChanged;
        _tunnelManager.StateChanged -= RaiseStateChanged;
        _tunnelManager.Dispose();
        try
        {
            _webHost.StopAsync().GetAwaiter().GetResult();
        }
        catch { }
    }
}

internal sealed class ServiceDeskLinkController : IDeskLinkController
{
    private readonly object _sync = new();
    private ServiceStatusSnapshot _snapshot;
    private readonly Timer _pollTimer;
    private bool _disposed;

    public ServiceDeskLinkController()
    {
        ServiceStatusSnapshot? initial = null;
        for (int i = 0; i < 10; i++)
        {
            initial = ServiceControlClient.GetStatus(600);
            if (initial is not null)
                break;
            Thread.Sleep(250);
        }
        _snapshot = initial ?? CreateEmptySnapshot();
        _pollTimer = new Timer(_ => PollInternal(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    public bool IsServiceMode => true;
    public int Port { get { lock (_sync) return _snapshot.Port; } }
    public string ConfigPath => AppConfig.GetProgramDataConfigPath();
    public bool IsPaused { get { lock (_sync) return _snapshot.Paused; } }
    public string CurrentPin { get { lock (_sync) return _snapshot.PinCode; } }
    public TunnelStatus TunnelStatus
    {
        get
        {
            lock (_sync)
                return Enum.TryParse<TunnelStatus>(_snapshot.TunnelStatus, true, out var st) ? st : TunnelStatus.Stopped;
        }
    }
    public string TunnelProvider { get { lock (_sync) return _snapshot.TunnelProvider; } }
    public string? PublicUrl { get { lock (_sync) return _snapshot.PublicUrl; } }
    public string? TunnelError { get { lock (_sync) return _snapshot.TunnelError; } }
    public string DesktopState { get { lock (_sync) return _snapshot.DesktopState; } }

    public event Action? StateChanged;

    public AppConfig GetConfigSnapshot()
    {
        lock (_sync)
            return _snapshot.Config.Clone();
    }

    public AppConfig UpdateConfig(Action<AppConfig> mutator)
    {
        AppConfig next;
        lock (_sync)
            next = _snapshot.Config.Clone();
        mutator(next);
        next.Normalize();
        ServiceControlClient.UpdateConfig(next);
        PollInternal();
        return next;
    }

    public string RegeneratePin()
    {
        string pin = ServiceControlClient.RegeneratePin() ?? CurrentPin;
        PollInternal();
        return pin;
    }

    public string GeneratePairingToken() =>
        ServiceControlClient.GetPairingToken() ?? string.Empty;

    public void SetPaused(bool paused)
    {
        ServiceControlClient.SetPaused(paused);
        PollInternal();
    }

    public IReadOnlyList<DeviceSession> GetActiveSessions()
    {
        lock (_sync)
            return _snapshot.Sessions;
    }

    public bool RevokeSessionById(string id)
    {
        bool ok = ServiceControlClient.RevokeSession(id);
        PollInternal();
        return ok;
    }

    public void RevokeAllSessions()
    {
        ServiceControlClient.RevokeAll();
        PollInternal();
    }

    public Task StartTunnelAsync(string provider)
    {
        ServiceControlClient.StartTunnel(provider);
        PollInternal();
        return Task.CompletedTask;
    }

    public void StopTunnel()
    {
        ServiceControlClient.StopTunnel();
        PollInternal();
    }

    public Task<(bool Ok, string? ChatId, string Message)> DetectTelegramChatAsync(string token) =>
        Task.Run(() => ServiceControlClient.DetectTelegramChat(token));

    public Task<(bool Ok, string Message)> TestTelegramAsync(string token, string chatId) =>
        Task.Run(() => ServiceControlClient.TestTelegram(token, chatId));

    public Task StopLocalServerAsync() => Task.CompletedTask;

    public void Refresh() => PollInternal();

    private void PollInternal()
    {
        if (_disposed)
            return;

        var fresh = ServiceControlClient.GetStatus(1200);
        if (fresh is null)
            return;

        lock (_sync)
            _snapshot = fresh;
        StateChanged?.Invoke();
    }

    private static ServiceStatusSnapshot CreateEmptySnapshot()
    {
        var cfg = new AppConfig();
        cfg.Normalize();
        return new ServiceStatusSnapshot(
            Ok: false,
            ServiceMode: true,
            Port: cfg.Port,
            PinCode: cfg.PinCode,
            Paused: cfg.Paused,
            TunnelStatus: TunnelStatus.Stopped.ToString(),
            TunnelProvider: cfg.TunnelProvider,
            PublicUrl: null,
            TunnelError: null,
            TunnelLogs: [],
            DesktopState: "unknown",
            Sessions: [],
            Config: cfg);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _pollTimer.Dispose();
    }
}
