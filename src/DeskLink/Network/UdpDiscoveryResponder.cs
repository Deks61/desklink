using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace DeskLink.Network;

public sealed class UdpDiscoveryResponder : IDisposable
{
    public const int DefaultDiscoveryPort = 8766;
    public const string DiscoveryRequest = "DESKLINK_DISCOVER";

    private readonly UdpClient? _udp;
    private readonly CancellationTokenSource _cts = new();
    private readonly byte[] _responseBytes;
    private Task? _loopTask;
    private bool _disposed;

    public int BoundPort { get; }
    public bool IsRunning => _loopTask is not null && BoundPort > 0;

    public UdpDiscoveryResponder(int httpPort, int discoveryPort = DefaultDiscoveryPort)
    {
        var payload = new
        {
            app = "DeskLink",
            name = Environment.MachineName,
            port = httpPort,
            version = "1.2.0"
        };
        _responseBytes = JsonSerializer.SerializeToUtf8Bytes(payload);

        try
        {
            _udp = new UdpClient(new IPEndPoint(IPAddress.Any, discoveryPort))
            {
                EnableBroadcast = true
            };
            BoundPort = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
            _loopTask = Task.Run(() => RunLoopAsync(_udp, _cts.Token));
        }
        catch (SocketException)
        {
            _udp?.Dispose();
            _udp = null;
            BoundPort = 0;
        }
    }

    private async Task RunLoopAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var received = await udp.ReceiveAsync(ct);
                string text = Encoding.UTF8.GetString(received.Buffer).Trim();
                if (text.StartsWith(DiscoveryRequest, StringComparison.OrdinalIgnoreCase))
                {
                    await udp.SendAsync(_responseBytes, received.RemoteEndPoint, ct);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                // Transient network error, keep listening.
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _cts.Cancel();
        try { _udp?.Dispose(); } catch { }
        try { _loopTask?.Wait(500); } catch { }
        _cts.Dispose();
    }
}
