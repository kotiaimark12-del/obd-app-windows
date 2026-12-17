using System.Net.Sockets;

namespace ObdScanner.Transport;

/// <summary>Wi-Fi ELM327 dongles. Typical: 192.168.0.10 : 35000.</summary>
public sealed class TcpTransport(string host, int port) : StreamTransport
{
    private TcpClient? _client;

    public override async Task OpenAsync(CancellationToken ct = default)
    {
        _client = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(5000);
        await _client.ConnectAsync(host, port, cts.Token);
        Stream = _client.GetStream();
    }

    public override ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return base.DisposeAsync();
    }
}
