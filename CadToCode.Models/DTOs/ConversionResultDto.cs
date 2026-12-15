using CadToCode.Models.Enums;

namespace CadToCode.Models.Dtos;

public class ConversionResultDto
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public int FileId { get; set; }
    public int? RunId { get; set; }
    public TargetFormat Target { get; set; }
    public string OutputFileName { get; set; } = string.Empty;

    /// <summary>Stored path of the output file. Never sent to the browser.</summary>
    public string? OutputFilePath { get; set; }

    public string? OutputSha256 { get; set; }

    /// <summary>False for results that start from an image or a trace.</summary>
    public bool IsVerified { get; set; }

    public FidelityReportDto Fidelity { get; set; } = new();

    public List<string> Warnings { get; set; } = new();

    public static ConversionResultDto Failed(string message) => new() { Success = false, ErrorMessage = message };
}
