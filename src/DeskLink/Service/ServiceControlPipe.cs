using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using DeskLink.Core;
using DeskLink.Network;
using DeskLink.Security;

namespace DeskLink.Service;

public sealed record ServiceStatusSnapshot(
    bool Ok,
    bool ServiceMode,
    int Port,
    string PinCode,
    bool Paused,
    string TunnelStatus,
    string TunnelProvider,
    string? PublicUrl,
    string? TunnelError,
    string[] TunnelLogs,
    string DesktopState,
    DeviceSession[] Sessions,
    AppConfig Config);

internal sealed class ServiceControlPipeServer : IAsyncDisposable
{
    public const string PipeName = "DeskLink_ServiceCtrl_v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ConfigStore _configStore;
    private readonly AuthService _auth;
    private readonly TunnelManager _tunnel;
    private readonly Func<string> _getDesktopState;
    private readonly Action<string> _requestTunnelStart;
    private readonly Action _requestTunnelStop;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loopTask;

    public ServiceControlPipeServer(
        ConfigStore configStore,
        AuthService auth,
        TunnelManager tunnel,
        Func<string> getDesktopState,
        Action<string> requestTunnelStart,
        Action requestTunnelStop)
    {
        _configStore = configStore;
        _auth = auth;
        _tunnel = tunnel;
        _getDesktopState = getDesktopState;
        _requestTunnelStart = requestTunnelStart;
        _requestTunnelStop = requestTunnelStop;
    }

    public void Start()
    {
        _loopTask = Task.Run(() => LoopAsync(_cts.Token));
    }

    private static PipeSecurity BuildPipeSecurity()
    {
        var ps = new PipeSecurity();
        ps.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));
        return ps;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = NamedPipeServerStreamAcl.Create(
                    PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 16 * 1024,
                    outBufferSize: 64 * 1024,
                    BuildPipeSecurity());

                await pipe.WaitForConnectionAsync(ct);

                using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
                await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                string? line = await reader.ReadLineAsync(ct);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    string response = await HandleAsync(line, ct);
                    await writer.WriteLineAsync(response);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                ServiceLog.Warn($"Control pipe error: {ex.Message}");
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<string> HandleAsync(string jsonLine, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            string cmd = root.TryGetProperty("cmd", out var cmdEl) ? cmdEl.GetString() ?? "" : "";

            switch (cmd)
            {
                case "status":
                    return JsonSerializer.Serialize(BuildStatusSnapshot(), JsonOptions);

                case "get_config":
                    return JsonSerializer.Serialize(new { ok = true, config = _configStore.GetSnapshot() }, JsonOptions);

                case "update_config":
                {
                    if (!root.TryGetProperty("config", out var cfgEl))
                        return "{\"ok\":false,\"error\":\"missing_config\"}";

                    var incoming = JsonSerializer.Deserialize<AppConfig>(cfgEl.GetRawText(), JsonOptions);
                    if (incoming is null)
                        return "{\"ok\":false,\"error\":\"invalid_config\"}";

                    var updated = _configStore.Update(c =>
                    {
                        c.SharedDirectory = incoming.SharedDirectory;
                        c.TunnelProvider = incoming.TunnelProvider;
                        c.CustomExternalUrl = incoming.CustomExternalUrl;
                        c.AutoStartTunnel = incoming.AutoStartTunnel;
                        c.DefaultScreenFps = incoming.DefaultScreenFps;
                        c.DefaultScreenQuality = incoming.DefaultScreenQuality;
                        c.DefaultScreenScale = incoming.DefaultScreenScale;
                        c.TelegramBotToken = incoming.TelegramBotToken;
                        c.TelegramChatId = incoming.TelegramChatId;
                        c.TelegramNotifyOnStart = incoming.TelegramNotifyOnStart;
                        c.TelegramIncludeQuickLogin = incoming.TelegramIncludeQuickLogin;
                    });
                    return JsonSerializer.Serialize(new { ok = true, config = updated }, JsonOptions);
                }

                case "regen_pin":
                {
                    string pin = _auth.RegeneratePin();
                    return JsonSerializer.Serialize(new { ok = true, pin }, JsonOptions);
                }

                case "get_pairing_token":
                {
                    string token = _auth.GeneratePairingToken();
                    return JsonSerializer.Serialize(new { ok = true, token }, JsonOptions);
                }

                case "set_paused":
                {
                    bool paused = root.TryGetProperty("paused", out var pEl) && pEl.GetBoolean();
                    _auth.SetPaused(paused);
                    return JsonSerializer.Serialize(new { ok = true, paused }, JsonOptions);
                }

                case "revoke_session":
                {
                    string? id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    bool ok = _auth.RevokeSessionById(id);
                    return JsonSerializer.Serialize(new { ok }, JsonOptions);
                }

                case "revoke_all":
                {
                    _auth.RevokeAllSessions();
                    return "{\"ok\":true}";
                }

                case "tunnel_start":
                {
                    string provider = root.TryGetProperty("provider", out var prEl)
                        ? prEl.GetString() ?? _configStore.GetSnapshot().TunnelProvider
                        : _configStore.GetSnapshot().TunnelProvider;
                    _requestTunnelStart(provider);
                    return "{\"ok\":true}";
                }

                case "tunnel_stop":
                {
                    _requestTunnelStop();
                    return "{\"ok\":true}";
                }

                case "telegram_detect_chat":
                {
                    string token = root.TryGetProperty("token", out var tEl)
                        ? tEl.GetString() ?? ""
                        : _configStore.GetSnapshot().TelegramBotToken;
                    var res = await TelegramNotifier.DetectLatestChatIdAsync(token, ct);
                    return JsonSerializer.Serialize(new { ok = res.Ok, chatId = res.ChatId, message = res.Message }, JsonOptions);
                }

                case "telegram_test":
                {
                    var snap = _configStore.GetSnapshot();
                    string token = root.TryGetProperty("token", out var tEl) ? tEl.GetString() ?? snap.TelegramBotToken : snap.TelegramBotToken;
                    string chatId = root.TryGetProperty("chatId", out var cEl) ? cEl.GetString() ?? snap.TelegramChatId : snap.TelegramChatId;
                    var res = await TelegramNotifier.SendTestMessageAsync(token, chatId, Environment.MachineName, ct);
                    return JsonSerializer.Serialize(new { ok = res.Ok, message = res.Message }, JsonOptions);
                }

                default:
                    return JsonSerializer.Serialize(new { ok = false, error = "unknown_cmd" }, JsonOptions);
            }
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message }, JsonOptions);
        }
    }

    private ServiceStatusSnapshot BuildStatusSnapshot()
    {
        var cfg = _configStore.GetSnapshot();
        return new ServiceStatusSnapshot(
            Ok: true,
            ServiceMode: true,
            Port: cfg.Port,
            PinCode: cfg.PinCode,
            Paused: cfg.Paused,
            TunnelStatus: _tunnel.Status.ToString(),
            TunnelProvider: _tunnel.Provider,
            PublicUrl: _tunnel.PublicUrl,
            TunnelError: _tunnel.LastError,
            TunnelLogs: _tunnel.GetRecentLogs().ToArray(),
            DesktopState: _getDesktopState(),
            Sessions: _auth.GetActiveSessions().ToArray(),
            Config: cfg);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loopTask is not null)
        {
            try { await _loopTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
        _cts.Dispose();
    }
}

public static class ServiceControlClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static bool IsPipeAvailable(int timeoutMs = 400)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", ServiceControlPipeServer.PipeName, PipeDirection.InOut);
            client.Connect(timeoutMs);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static ServiceStatusSnapshot? GetStatus(int timeoutMs = 2000)
    {
        string? resp = SendRaw(new { cmd = "status" }, timeoutMs);
        if (resp is null)
            return null;
        try
        {
            return JsonSerializer.Deserialize<ServiceStatusSnapshot>(resp, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static bool UpdateConfig(AppConfig cfg)
    {
        string? resp = SendRaw(new { cmd = "update_config", config = cfg }, 3000);
        return IsOk(resp);
    }

    public static string? RegeneratePin()
    {
        string? resp = SendRaw(new { cmd = "regen_pin" }, 2500);
        return ReadStringProp(resp, "pin");
    }

    public static string? GetPairingToken()
    {
        string? resp = SendRaw(new { cmd = "get_pairing_token" }, 2500);
        return ReadStringProp(resp, "token");
    }

    public static bool SetPaused(bool paused) =>
        IsOk(SendRaw(new { cmd = "set_paused", paused }, 2500));

    public static bool RevokeSession(string id) =>
        IsOk(SendRaw(new { cmd = "revoke_session", id }, 2500));

    public static bool RevokeAll() =>
        IsOk(SendRaw(new { cmd = "revoke_all" }, 2500));

    public static bool StartTunnel(string provider) =>
        IsOk(SendRaw(new { cmd = "tunnel_start", provider }, 3000));

    public static bool StopTunnel() =>
        IsOk(SendRaw(new { cmd = "tunnel_stop" }, 3000));

    public static (bool Ok, string? ChatId, string Message) DetectTelegramChat(string token)
    {
        string? resp = SendRaw(new { cmd = "telegram_detect_chat", token }, 18000);
        if (resp is null)
            return (false, null, "Служба не ответила.");
        try
        {
            using var doc = JsonDocument.Parse(resp);
            bool ok = doc.RootElement.TryGetProperty("ok", out var o) && o.GetBoolean();
            string? chatId = doc.RootElement.TryGetProperty("chatId", out var c) ? c.GetString() : null;
            string msg = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            return (ok, chatId, msg);
        }
        catch
        {
            return (false, null, "Ошибка ответа службы.");
        }
    }

    public static (bool Ok, string Message) TestTelegram(string token, string chatId)
    {
        string? resp = SendRaw(new { cmd = "telegram_test", token, chatId }, 18000);
        if (resp is null)
            return (false, "Служба не ответила.");
        try
        {
            using var doc = JsonDocument.Parse(resp);
            bool ok = doc.RootElement.TryGetProperty("ok", out var o) && o.GetBoolean();
            string msg = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            return (ok, msg);
        }
        catch
        {
            return (false, "Ошибка ответа службы.");
        }
    }

    private static string? SendRaw(object payload, int timeoutMs)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", ServiceControlPipeServer.PipeName, PipeDirection.InOut);
            client.Connect(Math.Min(timeoutMs, 2000));
            using var reader = new StreamReader(client, new UTF8Encoding(false), leaveOpen: true);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            string json = JsonSerializer.Serialize(payload, JsonOptions);
            writer.WriteLine(json);
            return reader.ReadLine();
        }
        catch
        {
            return null;
        }
    }

    private static bool IsOk(string? resp)
    {
        if (string.IsNullOrEmpty(resp))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(resp);
            return doc.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean();
        }
        catch
        {
            return false;
        }
    }

    private static string? ReadStringProp(string? resp, string propName)
    {
        if (string.IsNullOrEmpty(resp))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(resp);
            return doc.RootElement.TryGetProperty(propName, out var p) ? p.GetString() : null;
        }
        catch
        {
            return null;
        }
    }
}
