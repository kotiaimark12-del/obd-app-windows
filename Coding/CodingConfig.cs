using System.Text.Json;

namespace ObdScanner.Coding;

public class CodingModule
{
    public string Name { get; set; } = "";
    public string Request { get; set; } = "";    // CAN request ID, hex, e.g. "70E"
    public string Response { get; set; } = "";   // CAN response ID, hex
    public string Did { get; set; } = "0600";    // long-coding data identifier
}

public class CodingRecipe
{
    public string Name { get; set; } = "";
    public string Module { get; set; } = "";     // must equal a module Name
    public int Byte { get; set; }                // 0-based byte in the long coding
    public int Bit { get; set; }                 // 0-7 (0 = least significant)
    public int Value { get; set; } = 1;          // value to set the bit to
    public string? Note { get; set; }
}

public class CodingConfig
{
    public List<CodingModule> Modules { get; set; } = new();
    public List<CodingRecipe> Recipes { get; set; } = new();

    public static string PathOnDisk => Path.Combine(AppSettings.Folder, "coding.json");

    public static CodingConfig Load()
    {
        var opt = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, WriteIndented = true };
        try
        {
            if (File.Exists(PathOnDisk))
                return JsonSerializer.Deserialize<CodingConfig>(File.ReadAllText(PathOnDisk), opt) ?? new();
        }
        catch { }
        // Starter file. IDs follow the common VAG pattern (response = request + 0x6A) but are UNVERIFIED for your car.
        var cfg = new CodingConfig
        {
            Modules =
            {
                new() { Name = "Central electrics / BCM (09) - verify IDs", Request = "70E", Response = "778" },
                new() { Name = "Instrument cluster (17) - verify IDs",      Request = "714", Response = "77E" },
                new() { Name = "Gateway (19) - verify IDs",                 Request = "710", Response = "77A" },
            }
        };
        try { File.WriteAllText(PathOnDisk, JsonSerializer.Serialize(cfg, opt)); } catch { }
        return cfg;
    }
}
