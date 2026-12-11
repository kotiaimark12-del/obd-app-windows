namespace ObdScanner.Transport;

/// <summary>Anything that can talk to an ELM327-style adapter.</summary>
public interface IObdTransport : IAsyncDisposable
{
    Task OpenAsync(CancellationToken ct = default);
    /// <summary>Sends a command (CR appended) and returns the reply up to the '>' prompt.</summary>
    Task<string> SendAsync(string command, int timeoutMs = 4000, CancellationToken ct = default);
}
