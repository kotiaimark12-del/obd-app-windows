namespace ObdScanner.Obd;

/// <summary>Anything that can talk UDS to a single control module (used by the coding page).</summary>
public interface IUdsClient
{
    Task SelectModuleAsync(string reqId, string respId, CancellationToken ct = default);
    Task DeselectModuleAsync(CancellationToken ct = default);
    /// <summary>True if a module answers TesterPresent on this request/response CAN ID pair.</summary>
    Task<bool> ProbeAsync(uint reqId, uint respId, int timeoutMs, CancellationToken ct = default);
    Task<byte[]> UdsAsync(byte[] req, int timeoutMs = 6000, CancellationToken ct = default);
}
