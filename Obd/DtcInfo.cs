namespace ObdScanner.Obd;

public static class DtcInfo
{
    private static readonly Dictionary<string, string> Map = new()
    {
        ["P0011"] = "Intake camshaft timing over-advanced (bank 1)",
        ["P0016"] = "Crankshaft / camshaft position correlation",
        ["P0087"] = "Fuel rail pressure too low",
        ["P0101"] = "Mass air flow sensor range/performance",
        ["P0106"] = "MAP sensor range/performance",
        ["P0113"] = "Intake air temperature sensor high",
        ["P0117"] = "Coolant temperature sensor low",
        ["P0128"] = "Coolant thermostat below regulating temperature",
        ["P0171"] = "System too lean (bank 1)",
        ["P0172"] = "System too rich (bank 1)",
        ["P0174"] = "System too lean (bank 2)",
        ["P0300"] = "Random / multiple cylinder misfire",
        ["P0301"] = "Cylinder 1 misfire",
        ["P0302"] = "Cylinder 2 misfire",
        ["P0303"] = "Cylinder 3 misfire",
        ["P0304"] = "Cylinder 4 misfire",
        ["P0325"] = "Knock sensor circuit (bank 1)",
        ["P0335"] = "Crankshaft position sensor circuit",
        ["P0340"] = "Camshaft position sensor circuit",
        ["P0420"] = "Catalyst efficiency below threshold (bank 1)",
        ["P0430"] = "Catalyst efficiency below threshold (bank 2)",
        ["P0441"] = "EVAP purge flow incorrect",
        ["P0442"] = "EVAP small leak detected",
        ["P0455"] = "EVAP large leak detected",
        ["P0456"] = "EVAP very small leak detected",
        ["P0507"] = "Idle control system RPM higher than expected",
        ["P0562"] = "System voltage low",
        ["P0700"] = "Transmission control system fault",
    };

    public static string Describe(string code) => Map.TryGetValue(code, out var d) ? d : "No description in the built-in list";
}
