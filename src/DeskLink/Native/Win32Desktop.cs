using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DeskLink.Native;

public sealed record MonitorBoundsInfo(
    int Index,
    string Name,
    int Left,
    int Top,
    int Width,
    int Height,
    bool IsPrimary);

public static class Win32Desktop
{
    private const uint MAXIMUM_ALLOWED = 0x02000000;
    private const uint DESKTOP_READOBJECTS = 0x0001;
    private const uint DESKTOP_CREATEWINDOW = 0x0002;
    private const uint DESKTOP_WRITEOBJECTS = 0x0080;
    private const uint DESKTOP_SWITCHDESKTOP = 0x0100;
    private const uint DESKTOP_HOOKCONTROL = 0x0008;
    private const uint DESKTOP_ENUMERATE = 0x0040;
    private const uint DESKTOP_ACCESS =
        DESKTOP_READOBJECTS | DESKTOP_CREATEWINDOW | DESKTOP_HOOKCONTROL
        | DESKTOP_ENUMERATE | DESKTOP_WRITEOBJECTS | DESKTOP_SWITCHDESKTOP;

    private const int UOI_NAME = 2;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint CAPTUREBLT = 0x40000000;
    private const uint MONITORINFOF_PRIMARY = 0x00000001;

    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    private static readonly ImageCodecInfo? JpegCodec = ImageCodecInfo
        .GetImageEncoders()
        .FirstOrDefault(c => string.Equals(c.MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase));

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetThreadDesktop(IntPtr hDesktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr hDesktop);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformationW(
        IntPtr hObj,
        int nIndex,
        IntPtr pvInfo,
        int nLength,
        out int lpnLengthNeeded);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(
        IntPtr hdc,
        IntPtr lprcClip,
        MonitorEnumProc lpfnEnum,
        IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(
        IntPtr hdcDest,
        int nXDest,
        int nYDest,
        int nWidth,
        int nHeight,
        IntPtr hdcSrc,
        int nXSrc,
        int nYSrc,
        uint dwRop);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    [DllImport("sas.dll", SetLastError = true)]
    private static extern void SendSAS(bool asUser);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformationW(
        IntPtr hServer,
        uint sessionId,
        int wtsInfoClass,
        out IntPtr ppBuffer,
        out uint pBytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);

    public static bool IsConsoleSessionLocked()
    {
        uint sid = WTSGetActiveConsoleSessionId();
        if (sid == 0xFFFFFFFF)
            return true;

        // 1. Pre-login / no logged-on user in active console session.
        if (WTSQuerySessionInformationW(IntPtr.Zero, sid, 5 /* WTSUserName */, out IntPtr userBuf, out _))
        {
            try
            {
                string userName = Marshal.PtrToStringUni(userBuf) ?? string.Empty;
                if (string.IsNullOrWhiteSpace(userName))
                    return true;
            }
            finally
            {
                WTSFreeMemory(userBuf);
            }
        }

        // 2. WTSINFOEXW SessionFlags: 0 = WTS_SESSIONSTATE_LOCK, 1 = WTS_SESSIONSTATE_UNLOCK.
        if (WTSQuerySessionInformationW(IntPtr.Zero, sid, 25 /* WTSSessionInfoEx */, out IntPtr infoBuf, out uint bytesReturned))
        {
            try
            {
                int sidOffset = IntPtr.Size == 8 ? 8 : 4;
                int flagsOffset = IntPtr.Size == 8 ? 16 : 12;
                if (bytesReturned >= flagsOffset + 4)
                {
                    int level = Marshal.ReadInt32(infoBuf, 0);
                    uint infoSid = (uint)Marshal.ReadInt32(infoBuf, sidOffset);
                    if (level == 1 && infoSid == sid)
                    {
                        int sessionFlags = Marshal.ReadInt32(infoBuf, flagsOffset);
                        if (sessionFlags == 0)
                            return true;
                    }
                }
            }
            finally
            {
                WTSFreeMemory(infoBuf);
            }
        }

        // 3. Fallback: LogonUI.exe exists in the active console session while locked / signing in.
        try
        {
            var procs = Process.GetProcessesByName("LogonUI");
            try
            {
                foreach (var p in procs)
                {
                    if ((uint)p.SessionId == sid)
                        return true;
                }
            }
            finally
            {
                foreach (var p in procs)
                    p.Dispose();
            }
        }
        catch
        {
            // Ignore process enumeration failures.
        }

        return false;
    }

    public static string GetInputDesktopName()
    {
        IntPtr hDesk = OpenInputDesktopSafe();
        if (hDesk == IntPtr.Zero)
            return string.Empty;

        try
        {
            return GetDesktopObjectName(hDesk);
        }
        finally
        {
            CloseDesktop(hDesk);
        }
    }

    public static string GetNormalizedDesktopState()
    {
        if (IsConsoleSessionLocked())
            return "lockscreen";

        IntPtr hDesk = OpenInputDesktopSafe();
        if (hDesk == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            // In an interactive user process, ACCESS_DENIED (5) means the active input desktop
            // is a protected Secure Desktop (Winlogon / Lock Screen / UAC).
            return err == 5 ? "lockscreen" : "unknown";
        }

        try
        {
            return NormalizeDesktopState(GetDesktopObjectName(hDesk));
        }
        finally
        {
            CloseDesktop(hDesk);
        }
    }

    public static string NormalizeDesktopState(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return "unknown";
        if (string.Equals(rawName, "Default", StringComparison.OrdinalIgnoreCase))
            return "default";
        if (string.Equals(rawName, "Winlogon", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rawName, "Screen-saver", StringComparison.OrdinalIgnoreCase))
            return "lockscreen";
        return "unknown";
    }

    /// <summary>
    /// Attaches the current pure-background worker thread (no WinForms/WPF windows)
    /// to the currently active input desktop (e.g. Winlogon, Screen-saver, or Default).
    /// </summary>
    public static bool EnsureCurrentThreadOnInputDesktop(ref IntPtr currentDesktopHandle, ref string currentDesktopName)
    {
        IntPtr hDesk = OpenInputDesktopSafe();
        if (hDesk == IntPtr.Zero)
            return false;

        string name = GetDesktopObjectName(hDesk);
        if (currentDesktopHandle != IntPtr.Zero
            && !string.IsNullOrEmpty(name)
            && string.Equals(name, currentDesktopName, StringComparison.OrdinalIgnoreCase))
        {
            CloseDesktop(hDesk);
            return true;
        }

        if (!SetThreadDesktop(hDesk))
        {
            CloseDesktop(hDesk);
            return false;
        }

        if (currentDesktopHandle != IntPtr.Zero)
            CloseDesktop(currentDesktopHandle);

        currentDesktopHandle = hDesk;
        currentDesktopName = name;
        return true;
    }

    public static void ReleaseDesktopHandle(ref IntPtr currentDesktopHandle, ref string currentDesktopName)
    {
        if (currentDesktopHandle != IntPtr.Zero)
        {
            CloseDesktop(currentDesktopHandle);
            currentDesktopHandle = IntPtr.Zero;
        }
        currentDesktopName = string.Empty;
    }

    public static void WakeDisplay()
    {
        try
        {
            SetThreadExecutionState(ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);
        }
        catch
        {
            // Ignore non-fatal execution state errors.
        }
    }

    public static bool TrySendSas()
    {
        try
        {
            SendSAS(asUser: false);
            return true;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<MonitorBoundsInfo> EnumMonitors()
    {
        var list = new List<MonitorBoundsInfo>(2);
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(hMon, ref mi))
            {
                int width = mi.rcMonitor.Right - mi.rcMonitor.Left;
                int height = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                if (width > 0 && height > 0)
                {
                    list.Add(new MonitorBoundsInfo(
                        list.Count,
                        string.IsNullOrWhiteSpace(mi.szDevice) ? $"DISPLAY{list.Count + 1}" : mi.szDevice,
                        mi.rcMonitor.Left,
                        mi.rcMonitor.Top,
                        width,
                        height,
                        (mi.dwFlags & MONITORINFOF_PRIMARY) != 0));
                }
            }
            return true;
        }, IntPtr.Zero);

        // Keep deterministic ordering: primary monitor first, then by left/top.
        var ordered = list
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Left)
            .ThenBy(m => m.Top)
            .Select((m, idx) => m with { Index = idx })
            .ToArray();

        return ordered;
    }

    public static byte[]? CaptureMonitorJpeg(int monitorIndex, double scale, int quality)
    {
        if (JpegCodec is null)
            return null;

        var monitors = EnumMonitors();
        if (monitors.Count == 0)
            return null;

        int idx = Math.Clamp(monitorIndex, 0, monitors.Count - 1);
        var bounds = monitors[idx];
        double safeScale = Math.Clamp(scale, 0.25, 1.0);
        int safeQuality = Math.Clamp(quality, 20, 95);

        IntPtr hdcScreen = IntPtr.Zero;
        IntPtr hdcMem = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr hOld = IntPtr.Zero;

        try
        {
            hdcScreen = GetDC(IntPtr.Zero);
            if (hdcScreen == IntPtr.Zero)
                return null;

            hdcMem = CreateCompatibleDC(hdcScreen);
            if (hdcMem == IntPtr.Zero)
                return null;

            hBitmap = CreateCompatibleBitmap(hdcScreen, bounds.Width, bounds.Height);
            if (hBitmap == IntPtr.Zero)
                return null;

            hOld = SelectObject(hdcMem, hBitmap);
            bool bltOk = BitBlt(
                hdcMem,
                0,
                0,
                bounds.Width,
                bounds.Height,
                hdcScreen,
                bounds.Left,
                bounds.Top,
                SRCCOPY | CAPTUREBLT);

            if (!bltOk)
            {
                bltOk = BitBlt(
                    hdcMem,
                    0,
                    0,
                    bounds.Width,
                    bounds.Height,
                    hdcScreen,
                    bounds.Left,
                    bounds.Top,
                    SRCCOPY);
            }

            if (!bltOk)
                return null;

            SelectObject(hdcMem, hOld);
            hOld = IntPtr.Zero;

            using var raw = Image.FromHbitmap(hBitmap);
            Image target = raw;
            Bitmap? resized = null;
            try
            {
                if (safeScale < 0.99)
                {
                    int w = Math.Max(1, (int)Math.Round(bounds.Width * safeScale));
                    int h = Math.Max(1, (int)Math.Round(bounds.Height * safeScale));
                    resized = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                    using (var rg = Graphics.FromImage(resized))
                    {
                        rg.InterpolationMode = InterpolationMode.Bilinear;
                        rg.CompositingQuality = CompositingQuality.HighSpeed;
                        rg.PixelOffsetMode = PixelOffsetMode.HighSpeed;
                        rg.DrawImage(raw, 0, 0, w, h);
                    }
                    target = resized;
                }

                using var encParams = new EncoderParameters(1);
                encParams.Param[0] = new EncoderParameter(Encoder.Quality, (long)safeQuality);
                using var ms = new MemoryStream(64 * 1024);
                target.Save(ms, JpegCodec, encParams);
                return ms.ToArray();
            }
            finally
            {
                resized?.Dispose();
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hOld != IntPtr.Zero && hdcMem != IntPtr.Zero)
                SelectObject(hdcMem, hOld);
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
            if (hdcMem != IntPtr.Zero)
                DeleteDC(hdcMem);
            if (hdcScreen != IntPtr.Zero)
                ReleaseDC(IntPtr.Zero, hdcScreen);
        }
    }

    private static IntPtr OpenInputDesktopSafe()
    {
        IntPtr hDesk = OpenInputDesktop(0, false, MAXIMUM_ALLOWED);
        if (hDesk == IntPtr.Zero)
            hDesk = OpenInputDesktop(0, false, DESKTOP_ACCESS);
        return hDesk;
    }

    private static string GetDesktopObjectName(IntPtr hDesk)
    {
        const int bufferBytes = 512;
        IntPtr ptr = Marshal.AllocHGlobal(bufferBytes);
        try
        {
            if (!GetUserObjectInformationW(hDesk, UOI_NAME, ptr, bufferBytes, out _))
                return string.Empty;
            return Marshal.PtrToStringUni(ptr) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }
}
