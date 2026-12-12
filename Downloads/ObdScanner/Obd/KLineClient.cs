using System.Diagnostics;
using System.IO.Ports;

namespace ObdScanner.Obd;

public enum KLineInit { Auto, Fast, FiveBaud }

/// <summary>
/// Talks ISO 9141-2 and ISO 14230 (KWP2000) directly over a raw K-line serial cable (no ELM chip).
/// Fast init = 25 ms break + StartCommunication. Slow init = address 0x33 at 5 baud, then key bytes.
/// Works with FTDI-style K-line cables that echo TX back on RX (echo is auto-detected).
/// </summary>
public sealed class KLineClient(string portName, KLineInit init = KLineInit.Auto) : IObdClient, IAsyncDisposable
{
    private SerialPort? _port;
    private readonly List<byte> _pending = new();
    private readonly object _lock = new();
    private readonly Stopwatch _idle = Stopwatch.StartNew();
    private bool? _echo;          // null = not yet known
    private bool _kwpFraming;     // true = KWP2000 (length in format byte), false = ISO 9141-2 (68 6A F1)

    public string Version { get; } = "Raw K-line cable";
    public string Protocol { get; private set; } = "";

    public Task InitAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        lock (_lock)
        {
            _port = new SerialPort(portName, 10400, Parity.None, 8, StopBits.One)
            { ReadTimeout = 200, WriteTimeout = 1000 };
            _port.Open();
            Connect();
        }
    }, ct);

    // ---------- connect ----------
    private void Connect()
    {
        _echo = null;
        bool ok = false;
        if (init is KLineInit.Auto or KLineInit.Fast) ok = TryFastInit();
        if (!ok && init is KLineInit.Auto or KLineInit.FiveBaud) ok = TryFiveBaudInit();
        if (!ok) throw new IOException("ECU didn't answer the K-line wake-up. Check: ignition on, cable on OBD pin 7, correct COM port.");
        _idle.Restart();
    }

    private bool TryFastInit()
    {
        _kwpFraming = true;
        Wait(300);
        _port!.DiscardInBuffer(); _pending.Clear();
        _port.BreakState = true;  Wait(25);   // TiniL
        _port.BreakState = false; Wait(25);   // TWuP = 50 ms total

        var req = Build(new byte[] { 0x81 });  // StartCommunication: C1 33 F1 81 66
        _port.Write(req, 0, req.Length);
        ConsumeEcho(req);

        var resp = ReadFrame(500);
        if (resp is { Length: > 0 } && resp[0] == 0xC1)
        {
            Protocol = "KWP2000 fast init (ISO 14230-4)";
            return true;
        }
        return false;
    }

    private bool TryFiveBaudInit()
    {
        Wait(300);                               // bus idle (W0)
        _pending.Clear();
        SendFiveBaud(0x33);
        _port!.DiscardInBuffer();

        if (!WaitForByte(0x55, 2000)) return false;
        int kb1 = ReadByte(400), kb2 = ReadByte(400);
        if (kb1 < 0 || kb2 < 0) return false;

        Wait(30);                                // W4
        _port.Write(new[] { (byte)~kb2 }, 0, 1);
        int b = ReadByte(500);
        if (b == (byte)~kb2) { _echo = true; b = ReadByte(500); }   // cable echoed our byte
        else _echo = false;
        if (b != 0xCC) return false;             // ECU must answer with ~address

        _kwpFraming = kb1 != 0x08;               // 08 08 = ISO 9141-2, anything else = KWP
        Protocol = $"{(_kwpFraming ? "KWP2000 5-baud" : "ISO 9141-2")} (key bytes {kb1:X2} {kb2:X2})";
        return true;
    }

    private void SendFiveBaud(byte addr)
    {
        // start bit (0), 8 data bits LSB first, stop bit (1), 200 ms each. Break = line low.
        var bits = new List<bool> { false };
        for (int i = 0; i < 8; i++) bits.Add(((addr >> i) & 1) == 1);
        bits.Add(true);
        foreach (var bit in bits)
        {
            _port!.BreakState = !bit;
            Wait(200);
        }
        _port!.BreakState = false;
    }

    // ---------- requests ----------
    private List<byte[]> Transact(byte[] payload, int firstTimeoutMs, int nextTimeoutMs)
    {
        if (_idle.ElapsedMilliseconds > 4000) Connect();   // ECU sessions drop after ~5 s of silence

        var frame = Build(payload);
        _port!.DiscardInBuffer(); _pending.Clear();
        _port.Write(frame, 0, frame.Length);
        ConsumeEcho(frame);

        var results = new List<byte[]>();
        int timeout = firstTimeoutMs;
        while (true)
        {
            var data = ReadFrame(timeout);
            if (data == null) break;
            if (data.Length == 0) continue;                                   // bad checksum, skip
            if (data[0] == 0x7F)                                              // negative response
            {
                if (data.Length >= 3 && data[2] == 0x78) { timeout = firstTimeoutMs; continue; } // "pending"
                break;
            }
            results.Add(data);
            timeout = nextTimeoutMs;
        }
        if (results.Count > 0) _idle.Restart();
        return results;
    }

    public Task<byte[]?> QueryAsync(byte mode, byte pid, CancellationToken ct = default, int timeoutMs = 4000) =>
        Task.Run<byte[]?>(() =>
        {
            lock (_lock)
            {
                foreach (var f in Transact(new[] { mode, pid }, Math.Min(timeoutMs, 1500), 80))
                    if (f.Length >= 2 && f[0] == mode + 0x40 && f[1] == pid)
                        return f[2..];
                return null;
            }
        }, ct);

    public Task<List<string>> ReadDtcsAsync(CancellationToken ct = default, byte mode = 0x03) => Task.Run(() =>
    {
        lock (_lock)
        {
            var codes = new List<string>();
            foreach (var f in Transact(new byte[] { mode }, 1500, 200))
            {
                if (f[0] != mode + 0x40) continue;
                for (int i = 1; i + 1 < f.Length; i += 2)       // K-line: no count byte
                    if (f[i] != 0 || f[i + 1] != 0) codes.Add(Elm327.DecodeDtc(f[i], f[i + 1]));
            }
            return codes;
        }
    }, ct);

    public Task<byte[]?> FreezeFrameAsync(byte pid, CancellationToken ct = default) =>
        Task.Run<byte[]?>(() =>
        {
            lock (_lock)
            {
                foreach (var f in Transact(new byte[] { 0x02, pid, 0x00 }, 1500, 80))
                    if (f.Length >= 3 && f[0] == 0x42 && f[1] == pid) return f[3..];
                return null;
            }
        }, ct);

    public Task ClearDtcsAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        lock (_lock) Transact(new byte[] { 0x04 }, 3000, 100);
    }, ct);

    public Task<string?> ReadVinAsync(CancellationToken ct = default) => Task.Run<string?>(() =>
    {
        lock (_lock)
        {
            var chars = new List<char>();
            foreach (var f in Transact(new byte[] { 0x09, 0x02 }, 2000, 300))
                if (f.Length > 3 && f[0] == 0x49 && f[1] == 0x02)
                    foreach (var b in f.Skip(3))
                        if (b >= 0x20 && b < 0x7F) chars.Add((char)b);
            return chars.Count >= 17 ? new string(chars.Take(17).ToArray()) : null;
        }
    }, ct);

    // ---------- framing ----------
    private byte[] Build(byte[] data)
    {
        var f = new List<byte>();
        if (_kwpFraming) { f.Add((byte)(0xC0 | data.Length)); f.Add(0x33); f.Add(0xF1); }  // fmt, target, source
        else { f.Add(0x68); f.Add(0x6A); f.Add(0xF1); }
        f.AddRange(data);
        f.Add(Checksum(f));
        return f.ToArray();
    }

    /// <summary>Returns payload (header + checksum removed), empty array on bad checksum, null on timeout.</summary>
    private byte[]? ReadFrame(int firstTimeoutMs)
    {
        int first = ReadByte(firstTimeoutMs);
        if (first < 0) return null;
        var buf = new List<byte> { (byte)first };
        int dataStart;

        if (_kwpFraming)
        {
            int len = first & 0x3F;
            int hdr = (first & 0xC0) != 0 ? 2 : 0;
            for (int i = 0; i < hdr; i++) { int b = ReadByte(100); if (b < 0) return null; buf.Add((byte)b); }
            if (len == 0) { int b = ReadByte(100); if (b < 0) return null; len = b; buf.Add((byte)b); }
            for (int i = 0; i < len + 1; i++) { int b = ReadByte(100); if (b < 0) return null; buf.Add((byte)b); }
            dataStart = buf.Count - 1 - len;
        }
        else
        {
            // ISO 9141-2 has no length byte: a >25 ms gap ends the message.
            while (buf.Count < 16) { int b = ReadByte(25); if (b < 0) break; buf.Add((byte)b); }
            if (buf.Count < 5) return Array.Empty<byte>();
            dataStart = 3;
        }

        var body = buf.Take(buf.Count - 1).ToList();
        if (Checksum(body) != buf[^1]) return Array.Empty<byte>();
        return buf.Skip(dataStart).Take(buf.Count - 1 - dataStart).ToArray();
    }

    private static byte Checksum(List<byte> b) => (byte)(b.Sum(x => (int)x) & 0xFF);

    // ---------- low-level ----------
    private int ReadByte(int timeoutMs)
    {
        if (_pending.Count > 0) { var p = _pending[0]; _pending.RemoveAt(0); return p; }
        _port!.ReadTimeout = Math.Max(1, timeoutMs);
        try { return _port.ReadByte(); }
        catch (TimeoutException) { return -1; }
    }

    private bool WaitForByte(byte target, int totalMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < totalMs)
            if (ReadByte(200) == target) return true;
        return false;
    }

    /// <summary>K-line cables usually loop TX back to RX. Detect that and discard our own bytes.</summary>
    private void ConsumeEcho(byte[] sent)
    {
        if (_echo == false) return;
        var got = new List<byte>();
        for (int i = 0; i < sent.Length; i++)
        {
            int b = ReadByte(_echo == true ? 300 : 80);
            if (b < 0) break;
            got.Add((byte)b);
            if (b != sent[i]) break;
        }
        if (got.SequenceEqual(sent)) { _echo = true; return; }
        _echo ??= false;
        _pending.InsertRange(0, got);   // not an echo: it's the start of the reply
    }

    private static void Wait(double ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalMilliseconds < ms)
            if (ms - sw.Elapsed.TotalMilliseconds > 20) Thread.Sleep(1);
    }

    public ValueTask DisposeAsync()
    {
        try { if (_port is { IsOpen: true }) _port.BreakState = false; } catch { }
        _port?.Dispose();
        return ValueTask.CompletedTask;
    }
}
