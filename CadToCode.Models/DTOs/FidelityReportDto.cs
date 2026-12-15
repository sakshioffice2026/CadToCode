namespace CadToCode.Models.Dtos;

/// <summary>Result of re-reading a converted file and comparing it with its source.</summary>
public class FidelityReportDto
{
    public List<FidelityCheckDto> Checks { get; set; } = new();

    /// <summary>Entities that exist in the source but were not found in the output.</summary>
    public List<string> DroppedEntities { get; set; } = new();

    /// <summary>Entities that were kept but changed, for example a spline written as a polyline.</summary>
    public List<string> ApproximatedEntities { get; set; } = new();

    /// <summary>Estimated scale error in percent. Set only for conversions that start from an image.</summary>
    public double? ScaleErrorPercent { get; set; }

    public bool Passed => Checks.Count > 0 && Checks.All(c => c.Passed);

    public int DroppedCount => DroppedEntities.Count;

    public int ApproximatedCount => ApproximatedEntities.Count;
}

public class FidelityCheckDto
{
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Output { get; set; } = string.Empty;
    public bool Passed { get; set; }
}
