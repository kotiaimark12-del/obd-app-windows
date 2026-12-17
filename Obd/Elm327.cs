using ObdScanner.Transport;

namespace ObdScanner.Obd;

public sealed class Elm327(IObdTransport transport) : IObdClient, IUdsClient
{
    public string Version { get; private set; } = "";
    public string Protocol { get; private set; } = "";

    /// <summary>0 = auto, 3 = ISO 9141-2, 4 = KWP 5-baud, 5 = KWP fast, 6-9 = CAN.</summary>
    public int ForcedProtocol { get; set; }

    public async Task InitAsync(CancellationToken ct = default)
    {
        Version = Clean(await transport.SendAsync("ATZ", 6000, ct));
        foreach (var cmd in new[] { "ATE0", "ATL0", "ATS0", "ATH0" })
            await transport.SendAsync(cmd, 3000, ct);

        // K-line ECUs are slow: use the longest reply timeout.
        if (ForcedProtocol is >= 3 and <= 5) await transport.SendAsync("ATSTFF", 3000, ct);
        // 0 = auto covers CAN, ISO 9141-2 and KWP2000 (K-line).
        await transport.SendAsync($"ATSP{ForcedProtocol}", 3000, ct);

        // First real request triggers protocol search / K-line init (can take ~5-10 s).
        await QueryAsync(0x01, 0x00, ct, 15000);
        Protocol = Clean(await transport.SendAsync("ATDP", 3000, ct));
    }

    /// <summary>Forces a protocol: 3=ISO9141-2, 4=KWP 5-baud, 5=KWP fast, 6-9=CAN.</summary>
    public Task SetProtocolAsync(int n, CancellationToken ct = default) =>
        transport.SendAsync($"ATSP{n}", 3000, ct);

    /// <summary>Returns data bytes after the mode/PID echo, or null for NO DATA.</summary>
    public async Task<byte[]?> QueryAsync(byte mode, byte pid, CancellationToken ct = default, int timeoutMs = 4000)
    {
        var raw = await transport.SendAsync($"{mode:X2}{pid:X2}", timeoutMs, ct);
        var expect = $"{mode + 0x40:X2}{pid:X2}";
        foreach (var line in Lines(raw))
        {
            if (line.StartsWith(expect))
                return Hex(line[expect.Length..]);
        }
        ThrowIfError(raw);
        return null;
    }

    public async Task<string?> ReadVinAsync(CancellationToken ct = default)
    {
        var raw = await transport.SendAsync("0902", 6000, ct);
        var hex = string.Concat(Lines(raw).Select(StripFramePrefix));
        var i = hex.IndexOf("4902", StringComparison.Ordinal);
        if (i < 0) return null;
        var bytes = Hex(hex[(i + 4)..]).Where(b => b >= 0x20 && b < 0x7F).ToArray();
        return bytes.Length >= 17 ? new string(bytes.Skip(bytes.Length - 17).Select(b => (char)b).ToArray()) : null;
    }

    public async Task<List<string>> ReadDtcsAsync(CancellationToken ct = default, byte mode = 0x03)
    {
        var raw = await transport.SendAsync($"{mode:X2}", 6000, ct);
        var hex = string.Concat(Lines(raw).Select(StripFramePrefix));
        var i = hex.IndexOf($"{mode + 0x40:X2}", StringComparison.Ordinal);
        var result = new List<string>();
        if (i < 0) return result;
        var data = Hex(hex[(i + 2)..]);

        // CAN responses carry a DTC-count byte first; K-line ones don't.
        var proto = Clean(await transport.SendAsync("ATDPN", 3000, ct));
        if (proto.Length > 0 && "6789".Contains(proto[^1])) data = data.Skip(1).ToArray();

        for (int k = 0; k + 1 < data.Length; k += 2)
        {
            if (data[k] == 0 && data[k + 1] == 0) continue;
            result.Add(DecodeDtc(data[k], data[k + 1]));
        }
        return result;
    }

    public async Task<byte[]?> FreezeFrameAsync(byte pid, CancellationToken ct = default)
    {
        var raw = await transport.SendAsync($"02{pid:X2}00", 4000, ct);
        var expect = $"42{pid:X2}";
        foreach (var line in Lines(raw))
            if (line.StartsWith(expect)) return Hex(line[expect.Length..]).Skip(1).ToArray();   // skip frame number
        return null;
    }

    /// <summary>Mode 06: raw bytes after the "46" response byte (TID/CID/data groups, ECU-specific layout).</summary>
    public async Task<byte[]?> Mode06Async(CancellationToken ct = default)
    {
        var raw = await transport.SendAsync("0600", 6000, ct);
        var hex = string.Concat(Lines(raw).Select(StripFramePrefix));
        var i = hex.IndexOf("46", StringComparison.Ordinal);
        return i < 0 ? null : Hex(hex[(i + 2)..]);
    }

    /// <summary>Sends any AT or hex command and returns the raw reply (for the terminal).</summary>
    public Task<string> RawAsync(string cmd, CancellationToken ct = default) => transport.SendAsync(cmd.Trim(), 6000, ct);

    public async Task ClearDtcsAsync(CancellationToken ct = default) =>
        await transport.SendAsync("04", 5000, ct);

    // ---- UDS / car coding (CAN cars only) ----
    public async Task SelectModuleAsync(string reqId, string respId, CancellationToken ct = default)
    {
        await transport.SendAsync("ATCAF1", 3000, ct);
        await transport.SendAsync("ATSH" + reqId, 3000, ct);
        await transport.SendAsync("ATCRA" + respId, 3000, ct);
        await transport.SendAsync("ATSTFF", 3000, ct);
        _lastSt = -1;
    }

    public async Task DeselectModuleAsync(CancellationToken ct = default)
    {
        await transport.SendAsync("ATCAF1", 3000, ct);
        await transport.SendAsync("ATSH7DF", 3000, ct);
        await transport.SendAsync("ATCRA", 3000, ct);
    }

    private int _lastSt = -1;

    public async Task<bool> ProbeAsync(uint reqId, uint respId, int timeoutMs, CancellationToken ct = default)
    {
        if (_lastSt != timeoutMs)
        {
            await transport.SendAsync("ATCAF1", 2000, ct);
            await transport.SendAsync("ATST" + Math.Clamp(timeoutMs / 4, 1, 255).ToString("X2"), 2000, ct);
            _lastSt = timeoutMs;
        }
        await transport.SendAsync("ATSH" + reqId.ToString("X3"), 2000, ct);
        await transport.SendAsync("ATCRA" + respId.ToString("X3"), 2000, ct);
        var raw = await transport.SendAsync("3E00", timeoutMs + 2000, ct);
        var up = raw.ToUpperInvariant();
        if (up.Contains("NO DATA") || up.Contains("ERROR") || up.Contains("UNABLE") || up.Contains('?')) return false;
        return Hex(string.Concat(Lines(raw).Select(StripFramePrefix))).Length > 0;
    }

    /// <summary>Sends a UDS request and returns the positive response (SID+0x40 first). Throws if the module refuses.</summary>
    public async Task<byte[]> UdsAsync(byte[] req, int timeoutMs = 6000, CancellationToken ct = default)
    {
        byte[] resp;
        if (req.Length <= 7)
        {
            var raw = await transport.SendAsync(Convert.ToHexString(req), timeoutMs, ct);
            var up = raw.ToUpperInvariant();
            if (up.Contains("NO DATA") || up.Contains("ERROR") || up.Contains('?'))
                throw new IOException("No answer from module. Wrong CAN IDs, or the car uses VW TP2.0 instead of UDS.");
            resp = Hex(string.Concat(Lines(raw).Select(StripFramePrefix)));
        }
        else resp = await SendLongAsync(req, timeoutMs, ct);

        if (resp.Length == 0) throw new IOException("Empty reply from module.");
        if (resp[0] == 0x7F && resp.Length >= 3)
            throw new IOException($"Module refused (service {resp[1]:X2}, code {resp[2]:X2}: {Nrc(resp[2])}).");
        return resp;
    }

    // ELM327 can't split outgoing messages longer than 7 bytes, so do ISO-TP framing by hand.
    private async Task<byte[]> SendLongAsync(byte[] req, int timeoutMs, CancellationToken ct)
    {
        await transport.SendAsync("ATCAF0", 3000, ct);
        try
        {
            var ff = new byte[8];
            ff[0] = (byte)(0x10 | (req.Length >> 8)); ff[1] = (byte)req.Length;
            Array.Copy(req, 0, ff, 2, 6);
            var fc = (await transport.SendAsync(Convert.ToHexString(ff), 3000, ct)).Replace(" ", "");
            if (!fc.StartsWith("30")) throw new IOException("Module didn't accept the long message (no flow control): " + fc);

            int sent = 6, sn = 1; string last = "";
            while (sent < req.Length)
            {
                var cf = new byte[8]; Array.Fill(cf, (byte)0x55);
                cf[0] = (byte)(0x20 | (sn++ & 0xF));
                int n = Math.Min(7, req.Length - sent);
                Array.Copy(req, sent, cf, 1, n); sent += n;
                last = await transport.SendAsync(Convert.ToHexString(cf), timeoutMs, ct);
            }
            var b = Hex(string.Concat(Lines(last)));              // single frame: PCI byte, then data
            if (b.Length < 2) throw new IOException("No reply after write: " + Clean(last));
            return b[1..Math.Min(b.Length, 1 + (b[0] & 0x0F))];
        }
        finally { await transport.SendAsync("ATCAF1", 3000, ct); }
    }

    public static string Nrc(byte c) => c switch
    {
        0x11 => "service not supported", 0x12 => "sub-function not supported", 0x13 => "wrong length",
        0x22 => "conditions not correct (engine running? wrong session?)", 0x31 => "request out of range",
        0x33 => "security access required", 0x35 => "invalid key", 0x7E => "not supported in this session",
        0x7F => "not supported in this session", _ => "see UDS negative response codes"
    };

    // ---- helpers ----
    public static string DecodeDtc(byte a, byte b)
    {
        char sys = "PCBU"[a >> 6];
        return $"{sys}{(a >> 4) & 3}{a & 0xF:X}{b:X2}";
    }

    private static string Clean(string s) => s.Replace("\r", " ").Replace("\n", " ").Trim();

    private static IEnumerable<string> Lines(string raw) =>
        raw.Split('\r', '\n', StringSplitOptions.RemoveEmptyEntries)
           .Select(l => l.Replace(" ", "").ToUpperInvariant())
           .Where(l => !l.StartsWith("SEARCHING") && !l.StartsWith("BUSINIT"));

    // CAN multi-frame: "0:4902..." lines and a short length-header line.
    private static string StripFramePrefix(string l)
    {
        int c = l.IndexOf(':');
        if (c >= 0) return l[(c + 1)..];
        return l.Length <= 3 && l.All(Uri.IsHexDigit) ? "" : l;
    }

    private static byte[] Hex(string s)
    {
        var list = new List<byte>();
        for (int i = 0; i + 1 < s.Length; i += 2)
            if (byte.TryParse(s.AsSpan(i, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
                list.Add(b);
        return list.ToArray();
    }

    private static void ThrowIfError(string raw)
    {
        var u = raw.ToUpperInvariant();
        if (u.Contains("UNABLE TO CONNECT")) throw new IOException("Adapter can't reach the ECU (ignition on? wrong protocol?).");
        if (u.Contains("BUS INIT") && u.Contains("ERROR")) throw new IOException("K-line init failed.");
        if (u.Contains("CAN ERROR") || u.Contains("BUS ERROR")) throw new IOException("Bus error.");
    }
}
