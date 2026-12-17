using System.Text;

namespace ObdScanner.Obd;

public static class Readiness
{
    private static readonly string[] Spark = { "Catalyst", "Heated catalyst", "EVAP system", "Secondary air", "A/C refrigerant", "O2 sensor", "O2 sensor heater", "EGR system" };
    private static readonly string[] Diesel = { "NMHC catalyst", "NOx / SCR", "", "Boost pressure", "", "Exhaust gas sensor", "PM filter", "EGR / VVT" };

    /// <summary>Decodes Mode 01 PID 01 (4 bytes).</summary>
    public static string Describe(byte[] d)
    {
        var sb = new StringBuilder();
        bool mil = (d[0] & 0x80) != 0;
        bool diesel = (d[1] & 0x08) != 0;
        sb.AppendLine($"Check-engine light: {(mil ? "ON" : "off")}    Stored codes: {d[0] & 0x7F}");
        sb.AppendLine($"Engine type: {(diesel ? "compression (diesel)" : "spark (petrol)")}\n");

        void Row(string name, bool supported, bool incomplete)
        {
            if (supported && name != "") sb.AppendLine($"  {(incomplete ? "✖ not ready" : "✔ ready    ")}   {name}");
        }
        Row("Misfire", (d[1] & 1) != 0, (d[1] & 0x10) != 0);
        Row("Fuel system", (d[1] & 2) != 0, (d[1] & 0x20) != 0);
        Row("Components", (d[1] & 4) != 0, (d[1] & 0x40) != 0);
        var names = diesel ? Diesel : Spark;
        for (int i = 0; i < 8; i++)
            Row(names[i], ((d[2] >> i) & 1) != 0, ((d[3] >> i) & 1) != 0);
        return sb.ToString();
    }
}
