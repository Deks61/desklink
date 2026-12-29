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
}
