namespace DeskLink.Native;

public sealed class LocalDesktopBridge : IDesktopBridge
{
    private readonly InputService _input;
    private readonly ScreenCaptureService _screen;
    private readonly AudioService _audio;
    private readonly ClipboardService _clipboard;
    private readonly PowerService _power;

    public LocalDesktopBridge(
        InputService input,
        ScreenCaptureService screen,
        AudioService audio,
        ClipboardService clipboard,
        PowerService power)
    {
        _input = input;
        _screen = screen;
        _audio = audio;
        _clipboard = clipboard;
        _power = power;
    }

    public bool IsServiceMode => false;

    public string GetDesktopState() => Win32Desktop.GetNormalizedDesktopState();
    public void MoveRelative(int dx, int dy) => _input.MoveRelative(dx, dy);
    public void MoveAbsolute(double normX, double normY, int monitorIndex) => _input.MoveAbsolute(normX, normY, monitorIndex);
    public void MouseAction(string button, string action) => _input.MouseAction(button, action);
    public void Scroll(int deltaX, int deltaY) => _input.Scroll(deltaX, deltaY);
    public void TypeText(string text) => _input.TypeText(text);
    public void KeyAction(string key, bool down) => _input.KeyAction(key, down);
    public void SendKeyCombo(IReadOnlyList<string> keys) => _input.SendKeyCombo(keys);

    public IReadOnlyList<MonitorInfo> GetMonitors() => _screen.GetMonitors();
    public byte[]? CaptureJpeg(int monitorIndex, double scale, int quality) => _screen.CaptureJpeg(monitorIndex, scale, quality);

    public AudioState GetAudioState() => _audio.GetState();
    public AudioState SetVolume(int percent) => _audio.SetVolume(percent);
    public AudioState SetMute(bool muted) => _audio.SetMute(muted);
    public AudioState ToggleMute() => _audio.ToggleMute();

    public string GetClipboardText() => _clipboard.GetText();
    public void SetClipboardText(string text) => _clipboard.SetText(text);

    public void Lock() => _power.Lock();
    public void Sleep() => _power.Sleep();
    public void Shutdown(int delaySeconds = 0) => _power.Shutdown(delaySeconds);
    public void Restart(int delaySeconds = 0) => _power.Restart(delaySeconds);
    public void CancelScheduled() => _power.CancelScheduled();
    public PowerTimerState GetTimerState() => _power.GetTimerState();

    public Task<UnlockResult> UnlockAsync(string? password, bool pressEnter, bool useSas, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            string state = GetDesktopState();
            if (!string.Equals(state, "default", StringComparison.OrdinalIgnoreCase))
            {
                return new UnlockResult(
                    false,
                    "service_required",
                    "На ПК не включена «Служба Windows» — без неё Windows блокирует ввод пароля на экране блокировки. Откройте Настройки DeskLink на ПК и нажмите «Установить службу».");
            }

            return _input.ExecuteUnlockSequence(password, pressEnter, useSas, GetDesktopState);
        }, ct);

    public bool SendSas() => Win32Desktop.TrySendSas();

    public void Dispose()
    {
        // Local services do not own unmanaged long-lived resources.
    }
}
