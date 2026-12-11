namespace ObdScanner.Obd;

/// <summary>Common face for "ELM327 adapter" and "raw K-line cable" so the UI doesn't care which is used.</summary>
public interface IObdClient
{
    string Version { get; }
    string Protocol { get; }
    Task InitAsync(CancellationToken ct = default);
    Task<byte[]?> QueryAsync(byte mode, byte pid, CancellationToken ct = default, int timeoutMs = 4000);
    Task<string?> ReadVinAsync(CancellationToken ct = default);
    /// <summary>mode 0x03 = stored, 0x07 = pending, 0x0A = permanent.</summary>
    Task<List<string>> ReadDtcsAsync(CancellationToken ct = default, byte mode = 0x03);
    /// <summary>Mode 02 freeze-frame value for a PID (data bytes only).</summary>
    Task<byte[]?> FreezeFrameAsync(byte pid, CancellationToken ct = default);
    Task ClearDtcsAsync(CancellationToken ct = default);
}
