namespace ObdScanner.Obd;

public record PidInfo(byte Pid, string Name, string Unit, Func<byte[], double> Decode);

public static class Pids
{
    public static readonly PidInfo[] LiveSet =
    {
        new(0x04, "Engine load",    "%",    d => d[0] * 100.0 / 255),
        new(0x05, "Coolant temp",   "°C",   d => d[0] - 40),
        new(0x0C, "RPM",            "rpm",  d => (d[0] * 256 + d[1]) / 4.0),
        new(0x0D, "Speed",          "km/h", d => d[0]),
        new(0x0F, "Intake air temp","°C",   d => d[0] - 40),
        new(0x10, "MAF",            "g/s",  d => (d[0] * 256 + d[1]) / 100.0),
        new(0x11, "Throttle",       "%",    d => d[0] * 100.0 / 255),
        new(0x1F, "Engine run time",  "s",    d => d[0] * 256 + d[1]),
        new(0x31, "Dist. since clear","km",   d => d[0] * 256 + d[1]),
        new(0x4D, "Time run w/ MIL",  "min",  d => d[0] * 256 + d[1]),
        new(0x4E, "Time since clear","min",   d => d[0] * 256 + d[1]),
        new(0x5C, "Oil temp",         "°C",   d => d[0] - 40),
        new(0xA6, "Odometer",         "km",   d => ((d[0] * 16777216.0 + d[1] * 65536 + d[2] * 256 + d[3]) * 0.1)),
    };
}
