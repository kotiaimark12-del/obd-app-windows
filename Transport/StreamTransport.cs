using System.Text;

namespace ObdScanner.Transport;

/// <summary>Shared logic for any byte-stream transport (TCP, serial, ...).</summary>
public abstract class StreamTransport : IObdTransport
{
    protected Stream? Stream;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public abstract Task OpenAsync(CancellationToken ct = default);

    public async Task<string> SendAsync(string command, int timeoutMs = 4000, CancellationToken ct = default)
    {
        if (Stream is null) throw new InvalidOperationException("Not connected.");
        await _lock.WaitAsync(ct);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);

            var tx = Encoding.ASCII.GetBytes(command + "\r");
            await Stream.WriteAsync(tx, cts.Token);
            await Stream.FlushAsync(cts.Token);

            var sb = new StringBuilder();
            var buf = new byte[256];
            while (true)
            {
                int n = await Stream.ReadAsync(buf, cts.Token);
                if (n == 0) throw new IOException("Connection closed.");
                sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                if (sb.ToString().Contains('>')) break;
            }
            return sb.ToString().Replace(">", "").Trim();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No reply to '{command}'.");
        }
        finally { _lock.Release(); }
    }

    public virtual ValueTask DisposeAsync()
    {
        Stream?.Dispose();
        return ValueTask.CompletedTask;
    }
}
