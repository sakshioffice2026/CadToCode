namespace CadToCode.Models.Dtos;

public class FileSummaryDto
{
    public int Id { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string TypeLabel { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public int? EntityCount { get; set; }
    public int? LayerCount { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public string? DetectedUnit { get; set; }
    public string? ConfirmedUnit { get; set; }
    public decimal? ScaleFactor { get; set; }
    public bool IsUnitsConfirmed { get; set; }
    public bool IsVerified { get; set; }
    public List<string> Warnings { get; set; } = new();
}
