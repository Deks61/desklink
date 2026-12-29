using DeskLink.Core;
using Xunit;

namespace DeskLink.Tests;

public sealed class ConfigStoreTests : IDisposable
{
    private readonly string _tempDir;

    public ConfigStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "desklink-cfg-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void CreatesValidDefaults_AndPersistsUpdates()
    {
        string path = Path.Combine(_tempDir, "config.json");
        var store = new ConfigStore(path);
        var cfg = store.GetSnapshot();

        Assert.True(File.Exists(path));
        Assert.InRange(cfg.Port, 1024, 65535);
        Assert.True(AppConfig.IsValidPin(cfg.PinCode));
        Assert.Matches("^[0-9a-f]{16}$", cfg.MachineId);

        string originalMachineId = cfg.MachineId;
        store.Update(c =>
        {
            c.Port = 9876;
            c.PinCode = "112233";
            c.TunnelProvider = "cloudflared";
            c.Paused = true;
            c.TelegramBotToken = " 123:ABC ";
            c.TelegramChatId = " 42 ";
            c.TelegramNotifyOnStart = true;
            c.TelegramIncludeQuickLogin = true;
        });

        var reloaded = new ConfigStore(path).GetSnapshot();
        Assert.Equal(9876, reloaded.Port);
        Assert.Equal("112233", reloaded.PinCode);
        Assert.Equal("cloudflared", reloaded.TunnelProvider);
        Assert.True(reloaded.Paused);
        Assert.Equal(originalMachineId, reloaded.MachineId);
        Assert.Equal("123:ABC", reloaded.TelegramBotToken);
        Assert.Equal("42", reloaded.TelegramChatId);
        Assert.True(reloaded.TelegramNotifyOnStart);
        Assert.True(reloaded.TelegramIncludeQuickLogin);
    }
}
