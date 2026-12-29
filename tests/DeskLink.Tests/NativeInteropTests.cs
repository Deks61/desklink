using System.Runtime.InteropServices;
using DeskLink.Native;
using DeskLink.Network;
using Xunit;

namespace DeskLink.Tests;

public sealed class NativeInteropTests
{
    [Fact]
    public void InputStructSize_MatchesWin64Abi()
    {
        if (IntPtr.Size == 8)
            Assert.Equal(40, Marshal.SizeOf<InputService.INPUT>());
    }

    [Fact]
    public void AudioService_GetState_ReturnsValidRange()
    {
        var state = new AudioService().GetState();
        Assert.True(state.Available);
        Assert.InRange(state.Volume, 0, 100);
    }

    [Fact]
    public void ScreenCaptureService_FindsMonitor_AndCapturesJpegOrNull()
    {
        var svc = new ScreenCaptureService();
        var monitors = svc.GetMonitors();
        Assert.NotEmpty(monitors);

        byte[]? jpeg = svc.CaptureJpeg(0, 0.5, 50);
        if (jpeg is not null)
        {
            Assert.True(jpeg.Length > 100);
            Assert.Equal(0xFF, jpeg[0]);
            Assert.Equal(0xD8, jpeg[1]);
            Assert.Equal(0xFF, jpeg[2]);
        }
    }

    [Fact]
    public void NetworkDiscovery_ReturnsEndpointsWithoutThrowing()
    {
        var endpoints = NetworkDiscovery.GetEndpoints(8765);
        Assert.NotNull(endpoints);
        Assert.All(endpoints, e => Assert.StartsWith("http://", e.Url));
    }

    [Fact]
    public void Win32Desktop_EnumMonitors_AndDesktopState_Work()
    {
        var monitors = Win32Desktop.EnumMonitors();
        Assert.NotEmpty(monitors);
        Assert.True(monitors[0].Width > 0 && monitors[0].Height > 0);

        string state = Win32Desktop.GetNormalizedDesktopState();
        Assert.Contains(state, new[] { "default", "lockscreen", "unknown" });
        Assert.False(Win32Desktop.IsConsoleSessionLocked());
        Assert.Equal("default", state);
        Assert.Equal("lockscreen", Win32Desktop.NormalizeDesktopState("Winlogon"));
        Assert.Equal("lockscreen", Win32Desktop.NormalizeDesktopState("Screen-saver"));
        Assert.Equal("default", Win32Desktop.NormalizeDesktopState("Default"));
    }

    [Fact]
    public void ExecuteUnlockSequence_DoesNotTypePassword_WhenAlreadyUnlocked()
    {
        var input = new InputService();
        bool typed = false;
        var res = input.ExecuteUnlockSequence(
            "SuperSecret123",
            pressEnter: true,
            useSas: true,
            getDesktopState: () => "default",
            wakeDisplay: () => { },
            sendSas: () => true,
            sendKeyCombo: _ => { },
            typePassword: (_, _) => { typed = true; return true; },
            moveRelative: (_, _) => { },
            sleep: _ => { });

        Assert.True(res.Ok);
        Assert.Equal("already_unlocked", res.State);
        Assert.False(typed);
    }

    [Fact]
    public void ExecuteUnlockSequence_TypesAndUnlocks_WhenTransitioningFromLockscreen()
    {
        var input = new InputService();
        int pollCount = 0;
        string? typedPassword = null;
        var keys = new List<string>();
        bool sasSent = false;

        var res = input.ExecuteUnlockSequence(
            "1234",
            pressEnter: true,
            useSas: true,
            getDesktopState: () => (++pollCount >= 4 ? "default" : "lockscreen"),
            wakeDisplay: () => { },
            sendSas: () => { sasSent = true; return true; },
            sendKeyCombo: k => keys.Add(string.Join("+", k)),
            typePassword: (p, _) => { typedPassword = p; return true; },
            moveRelative: (_, _) => { },
            sleep: _ => { });

        Assert.True(res.Ok);
        Assert.Equal("unlocked", res.State);
        Assert.True(sasSent);
        Assert.Equal("1234", typedPassword);
        Assert.Contains("ctrl+a", keys);
        Assert.Contains("backspace", keys);
        Assert.Contains("enter", keys);
    }

    [Fact]
    public void ExecuteUnlockSequence_ReturnsInputBlocked_WhenSendInputFails()
    {
        var input = new InputService();
        var res = input.ExecuteUnlockSequence(
            "1234",
            pressEnter: true,
            useSas: false,
            getDesktopState: () => "lockscreen",
            wakeDisplay: () => { },
            sendSas: () => false,
            sendKeyCombo: _ => { },
            typePassword: (_, _) => false,
            moveRelative: (_, _) => { },
            sleep: _ => { });

        Assert.False(res.Ok);
        Assert.Equal("input_blocked", res.State);
    }
}
