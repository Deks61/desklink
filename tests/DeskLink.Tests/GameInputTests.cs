using DeskLink.Native;
using Xunit;

namespace DeskLink.Tests;

public sealed class GameInputTests
{
    [Theory]
    [InlineData("w", 0x57, false)]
    [InlineData("a", 0x41, false)]
    [InlineData("s", 0x53, false)]
    [InlineData("d", 0x44, false)]
    [InlineData("W", 0x57, false)]
    [InlineData(" q ", 0x51, false)]
    [InlineData("e", 0x45, false)]
    [InlineData("r", 0x52, false)]
    [InlineData("f", 0x46, false)]
    [InlineData("c", 0x43, false)]
    [InlineData("space", 0x20, false)]
    [InlineData("shift", 0x10, false)]
    [InlineData("lshift", 0xA0, false)]
    [InlineData("ctrl", 0x11, false)]
    [InlineData("lctrl", 0xA2, false)]
    [InlineData("alt", 0x12, false)]
    [InlineData("esc", 0x1B, false)]
    [InlineData("tab", 0x09, false)]
    [InlineData("enter", 0x0D, false)]
    [InlineData("up", 0x26, true)]
    [InlineData("down", 0x28, true)]
    [InlineData("left", 0x25, true)]
    [InlineData("right", 0x27, true)]
    [InlineData("1", 0x31, false)]
    [InlineData("4", 0x34, false)]
    [InlineData("f1", 0x70, false)]
    [InlineData("f12", 0x7B, false)]
    public void TryResolveKey_ResolvesGameKeysCorrectly(string key, ushort expectedVk, bool expectedExtended)
    {
        Assert.True(InputService.IsKnownKey(key));
        Assert.True(InputService.TryResolveKey(key, out ushort vk, out bool extended));
        Assert.Equal(expectedVk, vk);
        Assert.Equal(expectedExtended, extended);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("unknown_key")]
    [InlineData("f13")]
    [InlineData("ctrl+c")]
    public void TryResolveKey_RejectsUnknownOrInvalidKeys(string? key)
    {
        Assert.False(InputService.IsKnownKey(key));
        Assert.False(InputService.TryResolveKey(key, out ushort vk, out bool extended));
        Assert.Equal((ushort)0, vk);
        Assert.False(extended);
    }
}
