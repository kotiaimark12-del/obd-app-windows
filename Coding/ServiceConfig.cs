using System.Text.Json;

namespace ObdScanner.Coding;

public class ServiceStep
{
    public string Send { get; set; } = "";      // hex bytes, e.g. "10 03" or "31 01 FF 00"
    public string Expect { get; set; } = "";    // hex prefix the reply must start with (optional), e.g. "50"
    public int DelayMs { get; set; }
}

/// <summary>A service reset / relearn / actuator test: a list of UDS requests sent to one module.</summary>
public class ServiceRecipe
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Warning { get; set; } = "";
    public string RequestId { get; set; } = "";
    public string ResponseId { get; set; } = "";
    public List<ServiceStep> Steps { get; set; } = new();
    public List<ServiceStep> Finally { get; set; } = new();   // always sent at the end (e.g. "return control to ECU")
}

public class ServiceConfig
{
    public List<ServiceRecipe> Services { get; set; } = new();
    public static string PathOnDisk => Path.Combine(AppSettings.Folder, "services.json");

    public static ServiceConfig Load()
    {
        var opt = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, WriteIndented = true };
        try { if (File.Exists(PathOnDisk)) return JsonSerializer.Deserialize<ServiceConfig>(File.ReadAllText(PathOnDisk), opt) ?? new(); }
        catch { }
        var cfg = new ServiceConfig
        {
            Services =
            {
                new()
                {
                    Name = "Example: ping the engine ECU (TesterPresent)",
                    Description = "Harmless demo of the recipe format. Add your own verified reset / relearn / actuator-test sequences to services.json.",
                    RequestId = "7E0", ResponseId = "7E8",
                    Steps = { new() { Send = "3E 00", Expect = "7E" } }
                }
            }
        };
        try { File.WriteAllText(PathOnDisk, JsonSerializer.Serialize(cfg, opt)); } catch { }
        return cfg;
    }
}
