namespace CadToCode.Models.Dtos;

public static class FabricationDrawingCodes
{
    public const string Hub = "02";
    public const string Impeller = "03";
    public const string InletDamper = "04";
    public const string InletFlexible = "05";
    public const string OutletSilencer = "06";
    public const string BlowerDetails = "07";
}

public static class FabricationSizeKeys
{
    public const string InsideDiameter = "inside_diameter";
    public const string FlangeInner = "flange_id";
    public const string FlangePcd = "flange_pcd";
    public const string FlangeOuter = "flange_od";
    public const string FlangeHoleDia = "flange_hole_dia";
    public const string FlangeHoleCount = "flange_hole_count";
    public const string ImpellerOuterDiameter = "impeller_od";
    public const string HubBore = "hub_bore";
}

public sealed class FabricationTitleBlock
{
    public string CompanyName { get; set; } = "JITAMITRA ELECTRO ENGG PVT LTD";
    public string JobNo { get; set; } = string.Empty;
    public string DrawingNo { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Client { get; set; } = string.Empty;
    public string Project { get; set; } = string.Empty;
    public string PoNo { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string DrawnBy { get; set; } = string.Empty;
    public string CheckedBy { get; set; } = string.Empty;
    public string ApprovedBy { get; set; } = string.Empty;
    public string Revision { get; set; } = "R0";
    public string Scale { get; set; } = "NTS";
    public DateTime Date { get; set; } = DateTime.Today;
}

public sealed class FabricationRuleSet
{
    public Dictionary<string, double> Numbers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Texts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> UnverifiedKeys { get; set; } = new();

    public double Number(string key) =>
        Numbers.TryGetValue(key, out var value)
            ? value
            : throw new InvalidOperationException($"Fabrication rule '{key}' is missing.");

    public int Count(string key) => (int)Math.Round(Number(key));

    public string Text(string key) =>
        Texts.TryGetValue(key, out var value)
            ? value
            : throw new InvalidOperationException($"Fabrication rule '{key}' is missing.");
}

public sealed class FabricationPartInput
{
    public string DrawingCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DrawingNo { get; set; } = string.Empty;
    public bool Include { get; set; } = true;
    public Dictionary<string, double> Sizes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public double Size(string key) =>
        Sizes.TryGetValue(key, out var value) && double.IsFinite(value) && value > 0
            ? value
            : throw new InvalidOperationException($"Size '{key}' is required for {Name}.");
}

public sealed class FabricationGaReadResult
{
    public int JobId { get; set; }
    public string JobNo { get; set; } = string.Empty;
    public List<FabricationPartInput> Parts { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

public sealed class FabricationRequest
{
    public int JobId { get; set; }
    public FabricationTitleBlock TitleBlock { get; set; } = new();
    public List<FabricationPartInput> Parts { get; set; } = new();
}

public sealed class FabricationDrawingFile
{
    public string DrawingCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DrawingNo { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
}

public sealed class FabricationResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public int JobId { get; set; }
    public List<FabricationDrawingFile> Files { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}