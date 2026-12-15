
namespace CadToCode.Business.Conversion;

public sealed class LossReport
{
    public bool IsVerified { get; init; }

    public bool IsEquivalent { get; init; }

    public int SourceEntityCount { get; init; }

    public int OutputEntityCount { get; init; }

    public int DroppedEntityCount =>
        Math.Max(0, SourceEntityCount - OutputEntityCount);

    public double MaximumDeviationMillimeters { get; init; }

    public double ToleranceMillimeters { get; init; }

    public double? ScaleErrorPercent { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } =
        Array.Empty<string>();

    public IReadOnlyList<string> UnsupportedFeatures { get; init; } =
        Array.Empty<string>();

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
                return "Geometric differences or verification limitations were detected.";
            }

            return "No geometric differences were detected within the configured tolerance and available verification checks.";
        }
    }

    public static LossReport FromVerification(
        ConversionVerificationResult verification,
        IEnumerable<string>? additionalWarnings = null,
        double? scaleErrorPercent = null)
    {
        ArgumentNullException.ThrowIfNull(verification);

        var warnings = verification.Warnings
            .Concat(additionalWarnings ?? Array.Empty<string>())
            .Where(warning => !string.IsNullOrWhiteSpace(warning))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return new LossReport
        {
            IsVerified = verification.Success,
            IsEquivalent = verification.Success && verification.IsEquivalent,
            SourceEntityCount = Math.Max(0, verification.SourceEntityCount),
            OutputEntityCount = Math.Max(0, verification.ConvertedEntityCount),
            MaximumDeviationMillimeters =
                verification.MaximumDeviationMillimeters,
            ToleranceMillimeters = verification.ToleranceMillimeters,
            ScaleErrorPercent = scaleErrorPercent,
            Warnings = warnings
        };
    }

    public static LossReport Unverified(
        int sourceEntityCount,
        int outputEntityCount,
        IEnumerable<string>? warnings = null,
        double? scaleErrorPercent = null)
    {
        return new LossReport
        {
            IsVerified = false,
            IsEquivalent = false,
            SourceEntityCount = Math.Max(0, sourceEntityCount),
            OutputEntityCount = Math.Max(0, outputEntityCount),
            ScaleErrorPercent = scaleErrorPercent,
            Warnings = (warnings ?? Array.Empty<string>())
                .Where(warning => !string.IsNullOrWhiteSpace(warning))
                .Distinct(StringComparer.Ordinal)
                .ToArray()
        };
    }
}
