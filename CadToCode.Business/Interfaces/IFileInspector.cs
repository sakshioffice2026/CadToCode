using CadToCode.Database.Enums;

namespace CadToCode.Business.Interfaces;

public sealed class FileInspectionResult
{
    public bool IsSupported { get; init; }
    public string? ErrorMessage { get; init; }
    public FileKind Kind { get; init; } = FileKind.Unknown;
    public TrustLevel TrustLevel { get; init; } = TrustLevel.Unverified;
    public string TypeLabel { get; init; } = string.Empty;
    public int? EntityCount { get; init; }
    public int? LayerCount { get; init; }
    public double? Width { get; init; }
    public double? Height { get; init; }
    public string? DetectedUnit { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

public interface IFileInspector
{
    Task<FileInspectionResult> InspectAsync(Stream fileStream, string originalFileName, CancellationToken cancellationToken = default);
}
