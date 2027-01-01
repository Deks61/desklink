using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using DeskLink.Native;

namespace DeskLink.Service;

internal sealed class SessionAgentDesktopBridge : IDesktopBridge
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly PowerService _localPower = new();
    private readonly string _pipeBaseName = $"DeskLink_Agent_{Guid.NewGuid():N}";
    private readonly object _procSync = new();
    private readonly SemaphoreSlim _ctrlLock = new(1, 1);
    private readonly SemaphoreSlim _screenLock = new(1, 1);
    private readonly AutoResetEvent _sessionSignal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _watchdogThread;

    private Process? _agentProcess;
    private uint _agentSessionId = 0xFFFFFFFF;
    private NamedPipeClientStream? _ctrlPipe;
    private StreamReader? _ctrlReader;
    private StreamWriter? _ctrlWriter;
    private NamedPipeClientStream? _screenPipe;
    private bool _disposed;

    public bool IsServiceMode => true;

    public SessionAgentDesktopBridge()
    {
        _watchdogThread = new Thread(WatchdogLoop)
        {
            IsBackground = true,
            Name = "DeskLinkAgentWatchdog"
        };
        _watchdogThread.Start();
    }

    public void NotifySessionChanged()
    {
        try { _sessionSignal.Set(); } catch { }
    }

    public string GetDesktopState()
    {
        try
        {
            string? resp = SendCtrl(new { cmd = "desktop_state" }, timeoutMs: 2500);
            if (resp is null)
                return "unknown";
            using var doc = JsonDocument.Parse(resp);
            return doc.RootElement.TryGetProperty("state", out var s)
                ? s.GetString() ?? "unknown"
                : "unknown";
        }
        catch
        {
            return "unknown";
        }
    }

    public void MoveRelative(int dx, int dy) =>
        SendCtrlFire(new { cmd = "move_rel", dx, dy });

    public void MoveAbsolute(double normX, double normY, int monitorIndex) =>
        SendCtrlFire(new { cmd = "move_abs", x = normX, y = normY, monitor = monitorIndex });

    public void MouseAction(string button, string action) =>
        SendCtrlFire(new { cmd = "mouse", button, action });

    public void Scroll(int deltaX, int deltaY) =>
        SendCtrlFire(new { cmd = "scroll", dx = deltaX, dy = deltaY });

    public void TypeText(string text) =>
        SendCtrlFire(new { cmd = "text", text });

    public void KeyAction(string key, bool down) =>
        SendCtrlFire(new { cmd = "key_state", key, down });

    public void SendKeyCombo(IReadOnlyList<string> keys) =>
        SendCtrlFire(new { cmd = "key", keys });

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        try
        {
            string? resp = SendCtrl(new { cmd = "monitors" }, timeoutMs: 2500);
            if (resp is null)
                return [];
            using var doc = JsonDocument.Parse(resp);
            if (!doc.RootElement.TryGetProperty("monitors", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return [];

            return JsonSerializer.Deserialize<MonitorInfo[]>(arr.GetRawText(), JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public byte[]? CaptureJpeg(int monitorIndex, double scale, int quality)
    {
        if (!_screenLock.Wait(200))
            return null;

        try
        {
            var pipe = EnsureScreenPipe();
            if (pipe is null || !pipe.IsConnected)
                return null;

            byte[] req = new byte[16];
            BitConverter.TryWriteBytes(req.AsSpan(0, 4), monitorIndex);
            BitConverter.TryWriteBytes(req.AsSpan(4, 8), scale);
            BitConverter.TryWriteBytes(req.AsSpan(12, 4), quality);

            pipe.Write(req, 0, req.Length);
            pipe.Flush();

            byte[] lenBuf = new byte[4];
            if (!ReadExact(pipe, lenBuf))
            {
                ResetScreenPipe();
                return null;
            }

            int len = BitConverter.ToInt32(lenBuf, 0);
            if (len <= 0 || len > 16 * 1024 * 1024)
                return null;

            byte[] jpeg = new byte[len];
            if (!ReadExact(pipe, jpeg))
            {
                ResetScreenPipe();
                return null;
            }

            return jpeg;
        }
        catch
        {
            ResetScreenPipe();
            return null;
        }
        finally
        {
            _screenLock.Release();
        }
    }

    public AudioState GetAudioState() => ParseAudioResponse(SendCtrl(new { cmd = "audio_get" }, 2500));
    public AudioState SetVolume(int percent) => ParseAudioResponse(SendCtrl(new { cmd = "audio_set", volume = percent }, 2500));
    public AudioState SetMute(bool muted) => ParseAudioResponse(SendCtrl(new { cmd = "audio_set_mute", muted }, 2500));
    public AudioState ToggleMute() => ParseAudioResponse(SendCtrl(new { cmd = "audio_mute" }, 2500));

    public string GetClipboardText()
    {
        try
        {
            string? resp = SendCtrl(new { cmd = "clip_get" }, 3000);
            if (resp is null)
                return string.Empty;
            using var doc = JsonDocument.Parse(resp);
            return doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? string.Empty : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public void SetClipboardText(string text) =>
        SendCtrlFire(new { cmd = "clip_set", text });

    public void Lock() => SendCtrlFire(new { cmd = "lock" });
    public void Sleep() => _localPower.Sleep();
    public void Shutdown(int delaySeconds = 0) => _localPower.Shutdown(delaySeconds);
    public void Restart(int delaySeconds = 0) => _localPower.Restart(delaySeconds);
    public void CancelScheduled() => _localPower.CancelScheduled();
    public PowerTimerState GetTimerState() => _localPower.GetTimerState();

    public Task<UnlockResult> UnlockAsync(string? password, bool pressEnter, bool useSas, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            try
            {
                string? resp = SendCtrl(new { cmd = "unlock", password, pressEnter, useSas }, timeoutMs: 12000);
                if (resp is null)
                    return new UnlockResult(false, "agent_unavailable", "Агент экрана блокировки ещё запускается, попробуйте через пару секунд");

                var parsed = JsonSerializer.Deserialize<UnlockResult>(resp, JsonOptions);
                return parsed ?? new UnlockResult(false, "error", "Пустой ответ от агента");
            }
            catch (Exception ex)
            {
                return new UnlockResult(false, "error", ex.Message);
            }
        }, ct);

    public bool SendSas()
    {
        try
        {
            string? resp = SendCtrl(new { cmd = "sas" }, 3000);
            if (resp is null)
                return false;
            using var doc = JsonDocument.Parse(resp);
            return doc.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean();
        }
        catch
        {
            return false;
        }
    }

    private void WatchdogLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                EnsureAgentRunning();
            }
            catch (Exception ex)
            {
                ServiceLog.Error("Agent watchdog error", ex);
            }

            _sessionSignal.WaitOne(1500);
        }
    }

    private void EnsureAgentRunning()
    {
        uint activeSession = SessionLauncher.WTSGetActiveConsoleSessionId();
        if (activeSession == 0xFFFFFFFF)
            return;

        lock (_procSync)
        {
            bool alive = _agentProcess is not null && !_agentProcess.HasExited;
            if (alive && _agentSessionId == activeSession)
                return;

            StopAgentLocked();

            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                exePath = ServiceInstaller.InstallExePath;

            string args = $"--desktop-agent --pipe {_pipeBaseName} --parent-pid {Environment.ProcessId}";
            var proc = SessionLauncher.LaunchSystemProcessInActiveConsoleSession(exePath, args, out uint launchedSession);
            if (proc is not null)
            {
                _agentProcess = proc;
                _agentSessionId = launchedSession;
                ServiceLog.Info($"Started desktop agent PID={proc.Id} in session {launchedSession}");
            }
        }
    }

    private void StopAgentLocked()
    {
        ResetCtrlPipe();
        ResetScreenPipe();

        if (_agentProcess is not null)
        {
            try
            {
                if (!_agentProcess.HasExited)
                    _agentProcess.Kill(entireProcessTree: true);
            }
            catch { }
            finally
            {
                _agentProcess.Dispose();
                _agentProcess = null;
            }
        }
        _agentSessionId = 0xFFFFFFFF;
    }

    private void SendCtrlFire(object payload)
    {
        try
        {
            _ = SendCtrl(payload, timeoutMs: 2000);
        }
        catch { }
    }

    private string? SendCtrl(object payload, int timeoutMs)
    {
        if (!_ctrlLock.Wait(timeoutMs))
            return null;

        try
        {
            string json = JsonSerializer.Serialize(payload, JsonOptions);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    EnsureAgentRunning();
                    var pipe = EnsureCtrlPipe();
                    if (pipe is null || _ctrlWriter is null || _ctrlReader is null)
                    {
                        ResetCtrlPipe();
                        continue;
                    }

                    _ctrlWriter.WriteLine(json);
                    string? line = _ctrlReader.ReadLine();
                    if (line is not null)
                        return line;

                    ResetCtrlPipe();
                }
                catch
                {
                    ResetCtrlPipe();
                }
            }
            return null;
        }
        finally
        {
            _ctrlLock.Release();
        }
    }

    private NamedPipeClientStream? EnsureCtrlPipe()
    {
        if (_ctrlPipe is { IsConnected: true })
            return _ctrlPipe;

        ResetCtrlPipe();
        try
        {
            var client = new NamedPipeClientStream(".", _pipeBaseName + "_ctrl", PipeDirection.InOut, PipeOptions.None);
            client.Connect(3000);
            _ctrlPipe = client;
            _ctrlReader = new StreamReader(client, new UTF8Encoding(false), leaveOpen: true);
            _ctrlWriter = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            return client;
        }
        catch
        {
            ResetCtrlPipe();
            return null;
        }
    }

    private NamedPipeClientStream? EnsureScreenPipe()
    {
        if (_screenPipe is { IsConnected: true })
            return _screenPipe;

        ResetScreenPipe();
        try
        {
            var client = new NamedPipeClientStream(".", _pipeBaseName + "_screen", PipeDirection.InOut, PipeOptions.None);
            client.Connect(800);
            _screenPipe = client;
            return client;
        }
        catch
        {
            ResetScreenPipe();
            return null;
        }
    }

    private void ResetCtrlPipe()
    {
        try { _ctrlReader?.Dispose(); } catch { }
        try { _ctrlWriter?.Dispose(); } catch { }
        try { _ctrlPipe?.Dispose(); } catch { }
        _ctrlReader = null;
        _ctrlWriter = null;
        _ctrlPipe = null;
    }

    private void ResetScreenPipe()
    {
        try { _screenPipe?.Dispose(); } catch { }
        _screenPipe = null;
    }

    private static bool ReadExact(Stream stream, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read == 0)
                return false;
            offset += read;
        }
        return true;
    }

    private static AudioState ParseAudioResponse(string? resp)
    {
        if (string.IsNullOrEmpty(resp))
            return new AudioState(0, false, Available: false);

        try
        {
            using var doc = JsonDocument.Parse(resp);
            if (!doc.RootElement.TryGetProperty("audio", out var audio))
                return new AudioState(0, false, Available: false);
            return JsonSerializer.Deserialize<AudioState>(audio.GetRawText(), JsonOptions)
                ?? new AudioState(0, false, Available: false);
        }
        catch
        {
            return new AudioState(0, false, Available: false);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _cts.Cancel();
        _sessionSignal.Set();
        lock (_procSync)
        {
            StopAgentLocked();
        }
        _ctrlLock.Dispose();
        _screenLock.Dispose();
        _sessionSignal.Dispose();
        _cts.Dispose();
    }
}
