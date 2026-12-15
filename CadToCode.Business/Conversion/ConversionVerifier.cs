
using CadToCode.Business.Geometry;

namespace CadToCode.Business.Conversion;

/// <summary>
/// Compares geometry read from a source DXF with geometry read from a converted DXF.
/// Both documents are normalized to millimetres by DxfDocumentReader.
///
/// This verifier performs sampled geometric comparison and entity-type checks.
/// It does not prove complete CAD structural equivalence.
/// </summary>
public sealed class ConversionVerifier
{
    private const int MaximumComparisonPoints = 4_000;
    private const int MaximumExtractedPoints = 500_000;

    private readonly DxfDocumentReader _reader;

    public ConversionVerifier(DxfDocumentReader reader)
    {
        _reader = reader;
    }

    public async Task<ConversionVerificationResult> VerifyAsync(
        Stream source,
        Stream converted,
        double millimetersPerUnit,
        double toleranceMillimeters = 0.001,
        CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(millimetersPerUnit) ||
            millimetersPerUnit <= 0)
        {
            return ConversionVerificationResult.Failed(
                "A valid confirmed drawing scale is required.");
        }

        if (!double.IsFinite(toleranceMillimeters) ||
            toleranceMillimeters <= 0)
        {
            return ConversionVerificationResult.Failed(
                "The verification tolerance must be greater than zero.");
        }

        try
        {
            var sourceDocument = await _reader.ReadAsync(
                source,
                millimetersPerUnit,
                cancellationToken);

            var convertedDocument = await _reader.ReadAsync(
                converted,
                millimetersPerUnit,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            if (sourceDocument.Entities.Count == 0 ||
                convertedDocument.Entities.Count == 0)
            {
                return ConversionVerificationResult.Failed(
                    "Verification requires readable geometry in both drawings.");
            }

            var sourcePoints = GetComparisonPoints(sourceDocument);
            var convertedPoints = GetComparisonPoints(convertedDocument);

            if (sourcePoints.Count == 0 ||
                convertedPoints.Count == 0)
            {
                return ConversionVerificationResult.Failed(
                    "No comparable geometry could be extracted.");
            }

            var sourceToConverted = MaximumNearestDistance(
                sourcePoints,
                convertedPoints,
                cancellationToken);

            var convertedToSource = MaximumNearestDistance(
                convertedPoints,
                sourcePoints,
                cancellationToken);

            var maximumDeviation = Math.Max(
                sourceToConverted,
                convertedToSource);

            var sourceTypes = CountEntityTypes(sourceDocument);
            var convertedTypes = CountEntityTypes(convertedDocument);

            var entityTypesMatch = DictionariesEqual(
                sourceTypes,
                convertedTypes);

            var layersMatch = sourceDocument.Layers.SetEquals(
                convertedDocument.Layers);

            var geometryMatches =
                maximumDeviation <= toleranceMillimeters;

            var readerWarnings = sourceDocument.Warnings
                .Concat(convertedDocument.Warnings)
                .Where(warning => !string.IsNullOrWhiteSpace(warning))
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            var warnings = new List<string>();

            if (!entityTypesMatch)
            {
                warnings.Add(
                    "The source and converted drawings contain different entity-type counts.");
            }

            if (!layersMatch)
            {
                warnings.Add(
                    "The source and converted drawings contain different layer sets.");
            }

            if (!geometryMatches)
            {
                warnings.Add(
                    $"Maximum geometric deviation is {maximumDeviation:0.######} mm; " +
                    $"allowed tolerance is {toleranceMillimeters:0.######} mm.");
            }

            warnings.AddRange(readerWarnings);

            // The reader reports approximated curves, truncated drawings and
            // unsupported entities through its warnings. Such documents must
            // not be declared equivalent by this sampled comparison.
            var readerReportedLoss = readerWarnings.Length > 0;

            var equivalent =
                entityTypesMatch &&
                layersMatch &&
                geometryMatches &&
                !readerReportedLoss;

            if (readerReportedLoss)
            {
                warnings.Add(
                    "Equivalence was not accepted because the DXF reader reported approximations, skipped content, or other limitations.");
            }

            warnings.Add(
                "Verification uses sampled geometry and entity metadata; it does not establish complete CAD structural equivalence.");

            return new ConversionVerificationResult
            {
                Success = true,
                IsEquivalent = equivalent,
                SourceEntityCount = sourceDocument.Entities.Count,
                ConvertedEntityCount = convertedDocument.Entities.Count,
                SourceComparisonPointCount = sourcePoints.Count,
                ConvertedComparisonPointCount = convertedPoints.Count,
                MaximumDeviationMillimeters = maximumDeviation,
                ToleranceMillimeters = toleranceMillimeters,
                Warnings = warnings
                    .Distinct(StringComparer.Ordinal)
                    .ToArray()
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException ex)
        {
            return ConversionVerificationResult.Failed(ex.Message);
        }
        catch (IOException)
        {
            return ConversionVerificationResult.Failed(
                "A drawing could not be read during verification.");
        }
    }

    private static List<Point2> GetComparisonPoints(CadDocument document)
    {
        var points = new List<Point2>();

        foreach (var entity in document.Entities)
        {
            switch (entity)
            {
                case LineEntity line:
                    points.Add(line.Start);
                    points.Add(line.End);
                    break;

                case ArcEntity arc:
                    AddArcPoints(arc, points);
                    break;

                case CircleEntity circle:
                    for (var i = 0; i < 32; i++)
                    {
                        var angle = 2 * Math.PI * i / 32;

                        points.Add(new Point2(
                            circle.Center.X + circle.Radius * Math.Cos(angle),
                            circle.Center.Y + circle.Radius * Math.Sin(angle)));
                    }

                    break;

                case PolylineEntity polyline:
                    foreach (var vertex in polyline.Vertices)
                    {
                        points.Add(vertex.Point);
                    }

                    break;

                case TextEntity text:
                    points.Add(text.Position);
                    break;
            }

            if (points.Count >= MaximumExtractedPoints)
            {
                break;
            }
        }

        if (points.Count <= MaximumComparisonPoints)
        {
            return points;
        }

        var sampled = new List<Point2>(MaximumComparisonPoints);
        var interval = (double)points.Count / MaximumComparisonPoints;

        for (var i = 0; i < MaximumComparisonPoints; i++)
        {
            sampled.Add(points[(int)(i * interval)]);
        }

        return sampled;
    }

    private static void AddArcPoints(
        ArcEntity arc,
        ICollection<Point2> points)
    {
        var steps = Math.Max(
            2,
            (int)Math.Ceiling(
                Math.Abs(arc.SweepAngle) / (Math.PI / 16)));

        for (var i = 0; i <= steps; i++)
        {
            points.Add(
                arc.PointAt(
                    arc.StartAngle + arc.SweepAngle * i / steps));
        }
    }

    private static double MaximumNearestDistance(
        IReadOnlyList<Point2> points,
        IReadOnlyList<Point2> candidates,
        CancellationToken cancellationToken)
    {
        var maximum = 0d;

        for (var i = 0; i < points.Count; i++)
        {
            if ((i & 127) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var point = points[i];
            var nearestSquared = double.PositiveInfinity;

            for (var j = 0; j < candidates.Count; j++)
            {
                var dx = point.X - candidates[j].X;
                var dy = point.Y - candidates[j].Y;

                var distanceSquared = dx * dx + dy * dy;

                if (distanceSquared < nearestSquared)
                {
                    nearestSquared = distanceSquared;

                    if (nearestSquared == 0)
                    {
                        break;
                    }
                }
            }

            maximum = Math.Max(
                maximum,
                Math.Sqrt(nearestSquared));
        }

        return maximum;
    }

    private static Dictionary<string, int> CountEntityTypes(
        CadDocument document)
    {
        return document.Entities
            .GroupBy(
                entity => entity.GetType().Name,
                StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.Count(),
                StringComparer.Ordinal);
    }

    private static bool DictionariesEqual(
        IReadOnlyDictionary<string, int> first,
        IReadOnlyDictionary<string, int> second)
    {
        return first.Count == second.Count &&
               first.All(pair =>
                   second.TryGetValue(pair.Key, out var count) &&
                   count == pair.Value);
    }
}

public sealed class ConversionVerificationResult
{
    public bool Success { get; init; }

    public bool IsEquivalent { get; init; }

    public string? ErrorMessage { get; init; }

    public int SourceEntityCount { get; init; }

    public int ConvertedEntityCount { get; init; }

    public int SourceComparisonPointCount { get; init; }

    public int ConvertedComparisonPointCount { get; init; }

    public double MaximumDeviationMillimeters { get; init; }

    public double ToleranceMillimeters { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } =
        Array.Empty<string>();

    public static ConversionVerificationResult Failed(string message)
    {
        return new ConversionVerificationResult
        {
            Success = false,
            IsEquivalent = false,
            ErrorMessage = message
        };
    }
}
