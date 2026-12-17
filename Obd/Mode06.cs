namespace ObdScanner.Obd;

public record Mode06Result(byte Tid, ushort Cid, int Value, int Min, int Max, bool Fail)
{
    public override string ToString() =>
        $"TID {Tid:X2} CID {Cid:X4}   value {Value,6}   limits {Min}..{Max}   {(Fail ? "FAIL" : "pass")}";
}

public static class Mode06
{
    /// <summary>Parses a raw Mode 06 reply (ELM327 "0600..." style, already hex-decoded after the 46 byte).</summary>
    public static List<Mode06Result> Parse(byte[] d)
    {
        var list = new List<Mode06Result>();
        for (int i = 0; i + 8 <= d.Length; i += 9 <= d.Length - i ? 9 : 8)
        {
            if (i + 9 > d.Length) break;
            byte tid = d[i]; ushort cid = (ushort)((d[i + 1] << 8) | d[i + 2]);
            int val = (d[i + 4] << 8) | d[i + 5];
            int min = (d[i + 6] << 8) | d[i + 7];
            // Some ECUs send only value+min (7 bytes/entry); caller should prefer QueryAllAsync which separates by MID.
            list.Add(new Mode06Result(tid, cid, val, min, min, false));
        }
        return list;
    }
}
