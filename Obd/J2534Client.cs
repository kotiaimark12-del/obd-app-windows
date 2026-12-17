using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ObdScanner.Obd;

/// <summary>
/// OBD-II + UDS over a J2534 pass-thru device (ISO 15765 / CAN, 500 kbit/s). Windows only.
/// The device firmware does the ISO-TP framing, so long messages (coding writes) just work.
/// </summary>
public sealed class J2534Client(string dllPath) : IObdClient, IUdsClient, IAsyncDisposable
{
    private const uint ISO15765 = 6, FLOW_CONTROL_FILTER = 3, PAD = 0x40;
    private const int ERR_TIMEOUT = 0x09, ERR_BUFFER_EMPTY = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public uint ProtocolID, RxStatus, TxFlags, Timestamp, DataSize, ExtraDataIndex;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4128)] public byte[] Data;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int OpenD(IntPtr name, out uint dev);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int CloseD(uint dev);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int ConnectD(uint dev, uint proto, uint flags, uint baud, out uint chan);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int DisconnectD(uint chan);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int ReadD(uint chan, ref Msg m, ref uint n, uint timeout);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int WriteD(uint chan, ref Msg m, ref uint n, uint timeout);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int StartFilterD(uint chan, uint type, ref Msg mask, ref Msg pattern, ref Msg flow, out uint id);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int StopFilterD(uint chan, uint id);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int LastErrD(StringBuilder sb);

    private IntPtr _lib;
    private uint _dev, _chan;
    private bool _opened, _connected;
    private OpenD _open = null!; private CloseD _close = null!; private ConnectD _connect = null!; private DisconnectD _disconnect = null!;
    private ReadD _read = null!; private WriteD _write = null!; private StartFilterD _startFilter = null!; private StopFilterD _stopFilter = null!; private LastErrD _lastErr = null!;
    private readonly List<uint> _filters = new();
    private uint _txId = 0x7DF;
    private readonly object _lock = new();

    public string Version { get; private set; } = "J2534 pass-thru";
    public string Protocol { get; private set; } = "";

    public Task InitAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("J2534 drivers only exist for Windows.");
        lock (_lock)
        {
            try { _lib = NativeLibrary.Load(dllPath); }
            catch (BadImageFormatException)
            {
                throw new IOException("The driver and this app differ in 32/64-bit. Rebuild with -r win-x86 (most J2534 drivers are 32-bit) or -r win-x64.");
            }
            _open = Bind<OpenD>("PassThruOpen"); _close = Bind<CloseD>("PassThruClose");
            _connect = Bind<ConnectD>("PassThruConnect"); _disconnect = Bind<DisconnectD>("PassThruDisconnect");
            _read = Bind<ReadD>("PassThruReadMsgs"); _write = Bind<WriteD>("PassThruWriteMsgs");
            _startFilter = Bind<StartFilterD>("PassThruStartMsgFilter"); _stopFilter = Bind<StopFilterD>("PassThruStopMsgFilter");
            _lastErr = Bind<LastErrD>("PassThruGetLastError");

            Check(_open(IntPtr.Zero, out _dev)); _opened = true;
            Check(_connect(_dev, ISO15765, 0, 500000, out _chan)); _connected = true;
            SetFilter(0x7E8, 0x7E0);
            Version = "J2534: " + Path.GetFileNameWithoutExtension(dllPath);
            Protocol = "ISO 15765 CAN 500 kbit/s";
        }
    }, ct);

    private T Bind<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_lib, name));

    private void Check(int r)
    {
        if (r == 0) return;
        var sb = new StringBuilder(256);
        try { _lastErr(sb); } catch { }
        throw new IOException($"J2534 error 0x{r:X2}: {sb}");
    }

    // ---------- messages / filters ----------
    private static Msg NewMsg(uint txFlags) => new() { ProtocolID = ISO15765, TxFlags = txFlags, Data = new byte[4128] };

    private static void WriteId(byte[] d, uint id)
    { d[0] = (byte)(id >> 24); d[1] = (byte)(id >> 16); d[2] = (byte)(id >> 8); d[3] = (byte)id; }

    private static Msg IdMsg(uint id) { var m = NewMsg(PAD); m.DataSize = 4; WriteId(m.Data, id); return m; }

    private void SetFilter(uint respId, uint reqId)
    {
        var mask = IdMsg(0xFFFFFFFF); var pat = IdMsg(respId); var fc = IdMsg(reqId);
        Check(_startFilter(_chan, FLOW_CONTROL_FILTER, ref mask, ref pat, ref fc, out var id));
        _filters.Add(id);
    }

    private void ClearFilters()
    {
        foreach (var id in _filters) _stopFilter(_chan, id);
        _filters.Clear();
    }

    // ---------- request / response ----------
    private byte[]? Transact(byte[] payload, Func<byte[], bool> accept, int timeoutMs)
    {
        while (true)                                           // drop stale messages
        {
            var j = NewMsg(0); uint c = 1;
            if (_read(_chan, ref j, ref c, 0) != 0 || c == 0) break;
        }

        var tx = NewMsg(PAD);
        tx.DataSize = (uint)(4 + payload.Length);
        WriteId(tx.Data, _txId);
        Array.Copy(payload, 0, tx.Data, 4, payload.Length);
        uint n = 1;
        Check(_write(_chan, ref tx, ref n, 2000));

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var rx = NewMsg(0); uint cnt = 1;
            int r = _read(_chan, ref rx, ref cnt, 100);
            if (r == ERR_TIMEOUT || r == ERR_BUFFER_EMPTY || cnt == 0) continue;
            Check(r);
            if ((rx.RxStatus & 0x03) != 0 || rx.DataSize <= 4) continue;   // our own echo, or start-of-message marker
            var data = rx.Data.AsSpan(4, (int)rx.DataSize - 4).ToArray();
            if (data[0] == 0x7F && data.Length >= 3 && data[2] == 0x78) { sw.Restart(); continue; }   // "response pending"
            if (data[0] == 0x7F || accept(data)) return data;
        }
        return null;
    }

    // ---------- IObdClient ----------
    public Task<byte[]?> QueryAsync(byte mode, byte pid, CancellationToken ct = default, int timeoutMs = 4000) =>
        Task.Run<byte[]?>(() =>
        {
            lock (_lock)
            {
                var r = Transact(new[] { mode, pid }, d => d.Length >= 2 && d[0] == mode + 0x40 && d[1] == pid, Math.Min(timeoutMs, 1500));
                return r is { Length: >= 2 } && r[0] != 0x7F ? r[2..] : null;
            }
        }, ct);

    public Task<byte[]?> FreezeFrameAsync(byte pid, CancellationToken ct = default) =>
        Task.Run<byte[]?>(() =>
        {
            lock (_lock)
            {
                var r = Transact(new byte[] { 0x02, pid, 0x00 }, d => d.Length >= 3 && d[0] == 0x42 && d[1] == pid, 1500);
                return r is { Length: >= 3 } && r[0] != 0x7F ? r[3..] : null;
            }
        }, ct);

    public Task<List<string>> ReadDtcsAsync(CancellationToken ct = default, byte mode = 0x03) => Task.Run(() =>
    {
        lock (_lock)
        {
            var codes = new List<string>();
            var r = Transact(new[] { mode }, d => d[0] == mode + 0x40, 2000);
            if (r is { Length: > 2 } && r[0] == mode + 0x40)
                for (int i = 2; i + 1 < r.Length; i += 2)            // CAN: byte 1 is the DTC count
                    if (r[i] != 0 || r[i + 1] != 0) codes.Add(Elm327.DecodeDtc(r[i], r[i + 1]));
            return codes;
        }
    }, ct);

    public Task ClearDtcsAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        lock (_lock) Transact(new byte[] { 0x04 }, d => d[0] == 0x44, 3000);
    }, ct);

    public Task<string?> ReadVinAsync(CancellationToken ct = default) => Task.Run<string?>(() =>
    {
        lock (_lock)
        {
            var r = Transact(new byte[] { 0x09, 0x02 }, d => d.Length >= 3 && d[0] == 0x49 && d[1] == 0x02, 3000);
            if (r is not { Length: > 3 } || r[0] != 0x49) return null;
            var s = new string(r.Skip(3).Where(b => b >= 0x20 && b < 0x7F).Select(b => (char)b).ToArray());
            return s.Length >= 17 ? s[..17] : null;
        }
    }, ct);

    // ---------- IUdsClient ----------
    public Task SelectModuleAsync(string reqId, string respId, CancellationToken ct = default) => Task.Run(() =>
    {
        lock (_lock)
        {
            ClearFilters();
            _txId = Convert.ToUInt32(reqId, 16);
            SetFilter(Convert.ToUInt32(respId, 16), _txId);
        }
    }, ct);

    public Task DeselectModuleAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        lock (_lock) { ClearFilters(); _txId = 0x7DF; SetFilter(0x7E8, 0x7E0); }
    }, ct);

    public Task<bool> ProbeAsync(uint reqId, uint respId, int timeoutMs, CancellationToken ct = default) => Task.Run(() =>
    {
        lock (_lock)
        {
            ClearFilters(); _txId = reqId; SetFilter(respId, reqId);
            return Transact(new byte[] { 0x3E, 0x00 }, d => true, timeoutMs) != null;
        }
    }, ct);

    public Task<byte[]> UdsAsync(byte[] req, int timeoutMs = 6000, CancellationToken ct = default) => Task.Run(() =>
    {
        lock (_lock)
        {
            var r = Transact(req, d => d[0] == req[0] + 0x40, timeoutMs)
                    ?? throw new IOException("No answer from module. Wrong CAN IDs, or the car uses VW TP2.0 instead of UDS.");
            if (r[0] == 0x7F && r.Length >= 3)
                throw new IOException($"Module refused (service {r[1]:X2}, code {r[2]:X2}: {Elm327.Nrc(r[2])}).");
            return r;
        }
    }, ct);

    public ValueTask DisposeAsync()
    {
        try
        {
            if (_connected) { ClearFilters(); _disconnect(_chan); }
            if (_opened) _close(_dev);
            if (_lib != IntPtr.Zero) NativeLibrary.Free(_lib);
        }
        catch { }
        return ValueTask.CompletedTask;
    }
}
