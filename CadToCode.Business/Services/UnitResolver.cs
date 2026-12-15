using CadToCode.Business.Interfaces;
using CadToCode.Database.Enums;
using CadToCode.Models.Dtos;

namespace CadToCode.Business.Services.Files;

public sealed class UnitResolver : IUnitResolver
{
    private const int RequiredDimensions = 2;
    private const double MaxSpreadPercent = 10.0;

    private static readonly Dictionary<string, double> MillimetersPerUnit = new(StringComparer.Ordinal)
    {
        ["Millimeter"] = 1.0,
        ["Centimeter"] = 10.0,
        ["Meter"] = 1000.0,
        ["Inch"] = 25.4,
        ["Foot"] = 304.8
    };

    public bool TryGetMillimetersPerUnit(string unit, out double millimeters) =>
        MillimetersPerUnit.TryGetValue(unit ?? string.Empty, out millimeters);

    public UnitResolution Resolve(FileKind kind, UnitConfirmationDto confirmation)
    {
        if (kind == FileKind.Unknown)
        {
            return Invalid("The file type is not supported.");
        }

        if (kind == FileKind.Image)
        {
            return ResolveImage(confirmation.KnownDimensions);
        }

        if (!TryGetMillimetersPerUnit(confirmation.Unit, out _))
        {
            return Invalid("Choose a supported unit.");
        }

        if (confirmation.ScaleFactor <= 0)
        {
            return Invalid("The scale must be greater than zero.");
        }

        return new UnitResolution
        {
            IsValid = true,
            Unit = confirmation.Unit,
            ScaleFactor = confirmation.ScaleFactor
        };
    }

    private static UnitResolution ResolveImage(IReadOnlyList<KnownDimensionDto>? dimensions)
    {
        var valid = dimensions?
            .Where(d => d.PixelLength > 0 && d.LengthMm > 0)
            .ToList() ?? new List<KnownDimensionDto>();

        if (valid.Count < RequiredDimensions)
        {
            return Invalid("Enter at least 2 known dimensions in mm.");
        }

        var ratios = valid.Select(d => d.LengthMm / d.PixelLength).ToList();
        var mean = ratios.Average();
        var spread = (ratios.Max() - ratios.Min()) / mean * 100.0;

        if (!double.IsFinite(spread) || spread > MaxSpreadPercent)
        {
            return Invalid("The known dimensions do not agree with each other. Check them and try again.");
        }

        if (mean < 0.00000001 || mean > 1_000_000)
        {
            return Invalid("The known dimensions give an unusable scale.");
        }

        return new UnitResolution
        {
            IsValid = true,
            Unit = "Millimeter",
            ScaleFactor = Math.Round((decimal)mean, 8),
            ErrorPercent = Math.Round(spread / 2.0, 2)
        };
    }

    private static UnitResolution Invalid(string message) =>
        new() { IsValid = false, ErrorMessage = message };
}
