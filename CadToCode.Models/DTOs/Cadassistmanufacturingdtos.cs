namespace CadToCode.Models.Dtos;

public class CadAssistManufacturingRequest
{
    public int ProjectId { get; set; }
    public string? SessionId { get; set; }
    public int JobId { get; set; }
    public string Prompt { get; set; } = string.Empty;
    public List<string> PartKeys { get; set; } = new();
    public bool IncludeAllParts { get; set; } = true;
    public string? GaFileName { get; set; }
}

public class CadAssistEntityTraceDto
{
    public string Handle { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string Layer { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public class CadAssistManufacturingPartDto
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DrawingNumber { get; set; } = string.Empty;
    public int EntityCount { get; set; }
    public int SourceEntityCount { get; set; }
    public int FlaggedCount { get; set; }
    public int RemovedCount { get; set; }
    public List<CadAssistEntityTraceDto> Traces { get; set; } = new();
    public string FileName { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
}

public class CadAssistManufacturingResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public int JobId { get; set; }
    public string GaFileName { get; set; } = string.Empty;
    public List<CadAssistManufacturingPartDto> Parts { get; set; } = new();
    public List<string> Skipped { get; set; } = new();
    public List<string> SkippedSmall { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public int UnmatchedDimensions { get; set; }
    public int TotalFlagged { get; set; }
    public int TotalRemoved { get; set; }
    public string? ZipDownloadUrl { get; set; }
    public long ElapsedMs { get; set; }
}