namespace DeskLink.Native;

public interface IDesktopBridge : IDisposable
{
    bool IsServiceMode { get; }

    string GetDesktopState();
    void MoveRelative(int dx, int dy);
    void MoveAbsolute(double normX, double normY, int monitorIndex);
    void MouseAction(string button, string action);
    void Scroll(int deltaX, int deltaY);
    void TypeText(string text);
    void KeyAction(string key, bool down);
    void SendKeyCombo(IReadOnlyList<string> keys);

    IReadOnlyList<MonitorInfo> GetMonitors();
    byte[]? CaptureJpeg(int monitorIndex, double scale, int quality);

    AudioState GetAudioState();
    AudioState SetVolume(int percent);
    AudioState SetMute(bool muted);
    AudioState ToggleMute();

    string GetClipboardText();
    void SetClipboardText(string text);

    void Lock();
    void Sleep();
    void Shutdown(int delaySeconds = 0);
    void Restart(int delaySeconds = 0);
    void CancelScheduled();
    PowerTimerState GetTimerState();

    Task<UnlockResult> UnlockAsync(string? password, bool pressEnter, bool useSas, CancellationToken ct = default);
    bool SendSas();
}
