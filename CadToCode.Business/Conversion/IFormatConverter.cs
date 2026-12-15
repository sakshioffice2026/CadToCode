using CadToCode.Database.Entities;
using CadToCode.Database.Enums;
using CadToCode.Models.Enums;

namespace CadToCode.Business.Conversion;

public sealed class ConversionContext
{
    public ConversionContext(FileRecord file, TargetFormat target)
    {
        File = file;
        Target = target;
    }

    public FileRecord File { get; }

    public TargetFormat Target { get; }

    /// <summary>
    /// Millimetres per drawing unit, from the units the user confirmed. For images this is millimetres per pixel.
    /// Zero until units are confirmed. Converters must refuse to run while it is zero.
    /// </summary>
    public double MillimetersPerUnit { get; init; }

    /// <summary>Optional inputs for the conversion, such as a sheet size. Keys are case-insensitive.</summary>
    public IReadOnlyDictionary<string, string> Parameters { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public bool HasConfirmedUnits => MillimetersPerUnit > 0 && File.IsUnitsConfirmed;
}

public sealed class ConversionOutput
{
    public bool Success { get; init; }

    public string? ErrorMessage { get; init; }

    /// <summary>Name of the converted file, with the extension of the target format.</summary>
    public string OutputFileName { get; init; } = string.Empty;

    public byte[]? OutputBytes { get; init; }

    /// <summary>False when the conversion starts from an image or a trace. Such output is always Unverified.</summary>
    public bool IsVerified { get; init; }

    /// <summary>Estimated scale error in percent. Set only for conversions that start from an image.</summary>
    public double? ScaleErrorPercent { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    public static ConversionOutput Failed(string message) => new() { Success = false, ErrorMessage = message };
}

public interface IFormatConverter
{
    /// <summary>Stable name for logs and history, for example "dxf-version".</summary>
    string Key { get; }

    /// <summary>True when this converter handles the pair. Only the pair is checked, never the file content.</summary>
    bool CanConvert(FileKind source, TargetFormat target);

    /// <summary>
    /// Checks everything that can be refused before a job is queued, such as a missing DWG converter.
    /// Returns an error message, or null when the conversion may start.
    /// </summary>
    string? Validate(ConversionContext context);

    Task<ConversionOutput> ConvertAsync(ConversionContext context, CancellationToken cancellationToken = default);
}
