using System.Globalization;
using CadToCode.Business.Geometry;
using CadToCode.Database.Enums;
using CadToCode.Models.Constants;
using CadToCode.Models.Dtos;

namespace CadToCode.Business.Operations;

public sealed class MeasureOperation : IOperation
{
    private const int MaxLayerRows = 50;
    private const double FullTurn = 2 * Math.PI;
    private const double QuarterTurn = Math.PI / 2;

    public string Key => OperationKeys.Measure;

    public string DisplayName => "Measure";

    public IReadOnlyCollection<FileKind> SupportedKinds { get; } = new[] { FileKind.Dxf };

    public IReadOnlyList<OperationInputSpec> GetInputs(FileKind kind) => Array.Empty<OperationInputSpec>();

    public string? Validate(OperationContext context) =>
        context.HasGeometry ? null : "The drawing could not be read.";

    public Task<OperationOutcome> ExecuteAsync(OperationContext context, CancellationToken cancellationToken = default)
    {
        var document = context.Document;
        if (document is null)
        {
            return Task.FromResult(OperationOutcome.Failed("The drawing could not be read."));
        }

        var bounds = new Bounds();
        var layers = new SortedDictionary<string, LayerTotals>(StringComparer.OrdinalIgnoreCase);
        var lines = 0;
        var arcs = 0;
        var circles = 0;
        var polylines = 0;
        var texts = 0;
        var smallestDiameter = double.MaxValue;
        var largestDiameter = 0.0;
        var totalLength = 0.0;

        foreach (var entity in document.Entities)
        {
            cancellationToken.ThrowIfCancellationRequested();

            double length;

            switch (entity)
            {
                case LineEntity line:
                    bounds.Add(line.Start);
                    bounds.Add(line.End);
                    length = line.Start.DistanceTo(line.End);
                    lines++;
                    break;

                case ArcEntity arc:
                    AddArc(bounds, arc.Center, arc.Radius, arc.StartAngle, arc.SweepAngle);
                    length = arc.Radius * Math.Abs(arc.SweepAngle);
                    arcs++;
                    break;

                case CircleEntity circle:
                    bounds.Add(new Point2(circle.Center.X - circle.Radius, circle.Center.Y - circle.Radius));
                    bounds.Add(new Point2(circle.Center.X + circle.Radius, circle.Center.Y + circle.Radius));
                    length = FullTurn * circle.Radius;
                    smallestDiameter = Math.Min(smallestDiameter, circle.Radius * 2);
                    largestDiameter = Math.Max(largestDiameter, circle.Radius * 2);
                    circles++;
                    break;

                case PolylineEntity polyline:
                    length = MeasurePolyline(polyline, bounds);
                    polylines++;
                    break;

                case TextEntity:
                    texts++;
                    continue;

                default:
                    continue;
            }

            if (!double.IsFinite(length))
            {
                continue;
            }

            totalLength += length;

            if (!layers.TryGetValue(entity.Layer, out var totals))
            {
                totals = new LayerTotals();
                layers[entity.Layer] = totals;
            }

            totals.Count++;
            totals.Length += length;
        }

        if (!bounds.HasValue)
        {
            return Task.FromResult(OperationOutcome.Failed("The drawing has no lines, arcs, circles or polylines to measure."));
        }

        var measured = lines + arcs + circles + polylines;
        var skipped = document.Skipped.Values.Sum();

        var result = new OperationResultDto
        {
            Success = true,
            Operation = DisplayName,
            FileId = context.File.Id,
            IsVerified = context.File.Kind == FileKind.Dxf,
            Columns = new List<string> { "Item", "Value", "Unit" },
            Warnings = document.Warnings.ToList()
        };

        result.Rows.Add(Row("Overall width", Format(bounds.MaxX - bounds.MinX), "mm"));
        result.Rows.Add(Row("Overall height", Format(bounds.MaxY - bounds.MinY), "mm"));
        result.Rows.Add(Row("Lower left corner X", Format(bounds.MinX), "mm"));
        result.Rows.Add(Row("Lower left corner Y", Format(bounds.MinY), "mm"));
        result.Rows.Add(Row("Upper right corner X", Format(bounds.MaxX), "mm"));
        result.Rows.Add(Row("Upper right corner Y", Format(bounds.MaxY), "mm"));
        result.Rows.Add(Row("Total drawn length", Format(totalLength), "mm"));
        result.Rows.Add(Row("Lines", Count(lines), string.Empty));
        result.Rows.Add(Row("Arcs", Count(arcs), string.Empty));
        result.Rows.Add(Row("Circles", Count(circles), string.Empty));
        result.Rows.Add(Row("Polylines", Count(polylines), string.Empty));

        if (circles > 0)
        {
            result.Rows.Add(Row("Smallest circle diameter", Format(smallestDiameter), "mm"));
            result.Rows.Add(Row("Largest circle diameter", Format(largestDiameter), "mm"));
        }

        foreach (var layer in layers.Take(MaxLayerRows))
        {
            result.Rows.Add(Row(
                $"Layer {layer.Key} ({layer.Value.Count.ToString(CultureInfo.InvariantCulture)} entities)",
                Format(layer.Value.Length),
                "mm"));
        }

        if (layers.Count > MaxLayerRows)
        {
            result.Warnings.Add($"Only the first {MaxLayerRows} of {layers.Count} layers are listed.");
        }

        result.Checks.Add(new OperationCheckDto
        {
            Name = "Entities measured",
            Passed = measured > 0,
            Detail = $"{measured} measured"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Entity types not measured",
            Passed = skipped == 0,
            Detail = $"{skipped} skipped, {texts} text entities ignored"
        });

        if (skipped > 0)
        {
            result.Warnings.Add("Some entity types are not supported, so the extents and lengths may be incomplete.");
        }

        return Task.FromResult(new OperationOutcome { Result = result });
    }

    private static double MeasurePolyline(PolylineEntity polyline, Bounds bounds)
    {
        var vertices = polyline.Vertices;
        if (vertices.Count == 0)
        {
            return 0;
        }

        bounds.Add(vertices[0].Point);

        var length = 0.0;
        var segments = polyline.IsClosed ? vertices.Count : vertices.Count - 1;

        for (var i = 0; i < segments; i++)
        {
            var from = vertices[i];
            var to = vertices[(i + 1) % vertices.Count];
            bounds.Add(to.Point);

            var chord = from.Point.DistanceTo(to.Point);
            var bulge = from.Bulge;

            if (Math.Abs(bulge) < 1e-12 || chord <= 0 || !double.IsFinite(bulge))
            {
                length += chord;
                continue;
            }

            var sweep = 4 * Math.Atan(bulge);
            var radius = chord / 2 * (1 + bulge * bulge) / (2 * Math.Abs(bulge));
            length += radius * Math.Abs(sweep);

            // The centre lies on the left normal of the chord. The offset is signed, so it works for either bulge sign.
            var offset = chord / 2 * (1 - bulge * bulge) / (2 * bulge);
            var normalX = -(to.Point.Y - from.Point.Y) / chord;
            var normalY = (to.Point.X - from.Point.X) / chord;
            var center = new Point2(
                (from.Point.X + to.Point.X) / 2 + normalX * offset,
                (from.Point.Y + to.Point.Y) / 2 + normalY * offset);
            var start = Math.Atan2(from.Point.Y - center.Y, from.Point.X - center.X);

            AddArc(bounds, center, radius, start, sweep);
        }

        return length;
    }

    private static void AddArc(Bounds bounds, Point2 center, double radius, double start, double sweep)
    {
        if (!double.IsFinite(radius) || !double.IsFinite(start) || !double.IsFinite(sweep))
        {
            return;
        }

        if (sweep < 0)
        {
            start += sweep;
            sweep = -sweep;
        }

        sweep = Math.Min(sweep, FullTurn);

        bounds.Add(PointOn(center, radius, start));
        bounds.Add(PointOn(center, radius, start + sweep));

        var end = start + sweep;
        for (var quarter = Math.Ceiling(start / QuarterTurn); quarter * QuarterTurn <= end; quarter++)
        {
            bounds.Add(PointOn(center, radius, quarter * QuarterTurn));
        }
    }

    private static Point2 PointOn(Point2 center, double radius, double angle) =>
        new(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));

    private static List<string> Row(string item, string value, string unit) => new() { item, value, unit };

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private sealed class LayerTotals
    {
        public int Count { get; set; }

        public double Length { get; set; }
    }

    private sealed class Bounds
    {
        public bool HasValue { get; private set; }

        public double MinX { get; private set; }

        public double MinY { get; private set; }

        public double MaxX { get; private set; }

        public double MaxY { get; private set; }

        public void Add(Point2 point)
        {
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            {
                return;
            }

            if (!HasValue)
            {
                MinX = MaxX = point.X;
                MinY = MaxY = point.Y;
                HasValue = true;
                return;
            }

            MinX = Math.Min(MinX, point.X);
            MinY = Math.Min(MinY, point.Y);
            MaxX = Math.Max(MaxX, point.X);
            MaxY = Math.Max(MaxY, point.Y);
        }
    }
}
