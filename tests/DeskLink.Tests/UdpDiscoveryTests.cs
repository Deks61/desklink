using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DeskLink.Network;
using Xunit;

namespace DeskLink.Tests;

public sealed class UdpDiscoveryTests
{
    [Fact]
    public async Task Responder_RepliesWithMachineNameAndHttpPort()
    {
        using var responder = new UdpDiscoveryResponder(httpPort: 8765, discoveryPort: 0);
        Assert.True(responder.IsRunning);
        Assert.InRange(responder.BoundPort, 1, 65535);

        using var client = new UdpClient();
        byte[] req = Encoding.UTF8.GetBytes(UdpDiscoveryResponder.DiscoveryRequest);
        await client.SendAsync(req, new IPEndPoint(IPAddress.Loopback, responder.BoundPort));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var res = await client.ReceiveAsync(cts.Token);
        string json = Encoding.UTF8.GetString(res.Buffer);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("DeskLink", doc.RootElement.GetProperty("app").GetString());
        Assert.Equal(8765, doc.RootElement.GetProperty("port").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("name").GetString()));
    }
}
