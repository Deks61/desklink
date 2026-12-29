using DeskLink.Network;
using Xunit;

namespace DeskLink.Tests;

public sealed class TelegramNotifierTests
{
    [Fact]
    public void BuildStartupMessage_IncludesLinksAndLockState_WithoutSecretToken()
    {
        string msg = TelegramNotifier.BuildStartupMessage(
            "MY-PC",
            "https://abc123.trycloudflare.com",
            ["http://192.168.1.10:8765"],
            "lockscreen",
            isReconnect: false);

        Assert.Contains("MY-PC", msg);
        Assert.Contains("https://abc123.trycloudflare.com", msg);
        Assert.Contains("http://192.168.1.10:8765", msg);
        Assert.Contains("блокировки", msg);
    }

    [Fact]
    public void ParseLatestChatFromUpdatesJson_ExtractsLastChatIdAndName()
    {
        const string sample = """
            {
              "ok": true,
              "result": [
                {
                  "update_id": 1,
                  "message": { "chat": { "id": 111, "first_name": "Old" } }
                },
                {
                  "update_id": 2,
                  "message": { "chat": { "id": 987654321, "first_name": "Alex", "username": "alex_dev" } }
                }
              ]
            }
            """;

        var (chatId, name) = TelegramNotifier.ParseLatestChatFromUpdatesJson(sample);
        Assert.Equal("987654321", chatId);
        Assert.Equal("Alex (@alex_dev)", name);
    }
}
