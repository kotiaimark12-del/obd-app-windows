using Microsoft.Win32;

namespace ObdScanner.Obd;

public record J2534Device(string Name, string Dll);

/// <summary>Finds installed J2534 pass-thru drivers (Windows registry, PassThruSupport.04.04).</summary>
public static class J2534Registry
{
    public static List<J2534Device> List()
    {
        var res = new List<J2534Device>();
        if (!OperatingSystem.IsWindows()) return res;
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            try
            {
                using var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var root = hk.OpenSubKey(@"SOFTWARE\PassThruSupport.04.04");
                if (root == null) continue;
                foreach (var n in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(n);
                    var dll = k?.GetValue("FunctionLibrary") as string;
                    var name = k?.GetValue("Name") as string ?? n;
                    if (!string.IsNullOrEmpty(dll) && !res.Any(d => d.Dll.Equals(dll, StringComparison.OrdinalIgnoreCase)))
                        res.Add(new J2534Device(name, dll));
                }
            }
            catch { }
        }
        return res;
    }

    /// <summary>hint = part of the device name, or a full path to the driver DLL.</summary>
    public static string Resolve(string hint)
    {
        hint = hint.Trim();
        if (hint.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && File.Exists(hint)) return hint;
        var all = List();
        var m = all.FirstOrDefault(d => d.Name.Contains(hint, StringComparison.OrdinalIgnoreCase))
                ?? (hint == "" ? all.FirstOrDefault() : null);
        if (m != null) return m.Dll;
        throw new IOException(all.Count == 0
            ? "No J2534 driver found. Install the device's J2534 driver on Windows first."
            : $"No J2534 device matching '{hint}'. Installed: " + string.Join(", ", all.Select(d => d.Name)));
    }
}
