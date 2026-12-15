
namespace CadToCode.Models.Dtos;

public class OperationResultDto
{
    public bool Success { get; set; }

    public string? ErrorMessage { get; set; }

    public string Operation { get; set; } = string.Empty;

    public int FileId { get; set; }

    public bool IsVerified { get; set; }

    public List<string> Columns { get; set; } = new();

    public List<List<string>> Rows { get; set; } = new();

    public List<OperationCheckDto> Checks { get; set; } = new();

    public List<string> Warnings { get; set; } = new();

    public ConversionLossReportDto? LossReport { get; set; }

    public static OperationResultDto Failed(string message) => new()
    {
        Success = false,
        ErrorMessage = message
    };
}

public class OperationCheckDto
{
    public string Name { get; set; } = string.Empty;

    public bool Passed { get; set; }

    public string Detail { get; set; } = string.Empty;
}

public class ConversionLossReportDto
{
    public bool IsVerified { get; set; }

    public bool IsEquivalent { get; set; }

    public int SourceEntityCount { get; set; }

    public int OutputEntityCount { get; set; }

    public int DroppedEntityCount =>
        Math.Max(0, SourceEntityCount - OutputEntityCount);

    public double MaximumDeviationMillimeters { get; set; }

    public double ToleranceMillimeters { get; set; }

    public double? ScaleErrorPercent { get; set; }

    public List<string> Warnings { get; set; } = new();

    public List<string> UnsupportedFeatures { get; set; } = new();

    public string Summary
    {
        get
        {
            if (!IsVerified)
            {
                return "Conversion completed without geometric verification.";
            }

            if (!IsEquivalent)
            {
                return "Geometric differences were detected.";
            }

            return "No geometric differences were detected within the configured tolerance.";
        }
    }
}
