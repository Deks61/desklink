namespace DeskLink.Native;

public sealed record MonitorInfo(int Index, string Name, int Width, int Height, bool IsPrimary);

public sealed class ScreenCaptureService
{
    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var monitors = Win32Desktop.EnumMonitors();
        var list = new List<MonitorInfo>(monitors.Count);
        foreach (var m in monitors)
            list.Add(new MonitorInfo(m.Index, m.Name, m.Width, m.Height, m.IsPrimary));
        return list;
    }

    public byte[]? CaptureJpeg(int monitorIndex, double scale, int quality) =>
        Win32Desktop.CaptureMonitorJpeg(monitorIndex, scale, quality);
}
