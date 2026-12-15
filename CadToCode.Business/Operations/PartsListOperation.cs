using System.Globalization;
using CadToCode.Business.Geometry;
using CadToCode.Database.Enums;
using CadToCode.Models.Constants;
using CadToCode.Models.Dtos;

namespace CadToCode.Business.Operations;

public sealed class PartsListOperation : IOperation
{
    private const double RelativeTolerance = 0.001;
    private const double LengthFloorMm = 0.05;

    public string Key => OperationKeys.PartsList;

    public string DisplayName => "Parts list";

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

        var loops = LoopBuilder.Build(document, cancellationToken);
        if (loops.Regions.Count == 0)
        {
            return Task.FromResult(OperationOutcome.Failed("No closed outlines were found in the drawing."));
        }

        var groups = new List<Group>();
        foreach (var region in loops.Regions.OrderByDescending(r => r.NetArea))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var signature = Signature.From(region);
            var group = groups.FirstOrDefault(g => g.Signature.Matches(signature));

            if (group is null)
            {
                groups.Add(new Group(signature, region));
            }
            else
            {
                group.Quantity++;
            }
        }

        var result = new OperationResultDto
        {
            Success = true,
            Operation = DisplayName,
            FileId = context.File.Id,
            IsVerified = context.File.Kind == FileKind.Dxf,
            Columns = new List<string> { "Item", "Qty", "Length (mm)", "Width (mm)", "Net area (mm2)", "Cut length (mm)", "Holes", "Layer" },
            Warnings = document.Warnings.ToList()
        };

        for (var i = 0; i < groups.Count; i++)
        {
            var region = groups[i].Region;
            var (length, width) = MinimumBox(region.Outer.Outline);
            var cutLength = region.Outer.Perimeter + region.Holes.Sum(h => h.Perimeter);

            result.Rows.Add(new List<string>
            {
                (i + 1).ToString(CultureInfo.InvariantCulture),
                groups[i].Quantity.ToString(CultureInfo.InvariantCulture),
                Format(length),
                Format(width),
                Format(region.NetArea),
                Format(cutLength),
                region.Holes.Count.ToString(CultureInfo.InvariantCulture),
                region.Outer.Layer
            });
        }

        result.Checks.Add(new OperationCheckDto
        {
            Name = "All lines belong to closed outlines",
            Passed = loops.OpenEdges == 0,
            Detail = $"{loops.OpenEdges} open edges ignored"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "No branched outlines",
            Passed = loops.BranchedOutlines == 0,
            Detail = $"{loops.BranchedOutlines} branched outlines not counted"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Duplicate entities",
            Passed = true,
            Detail = $"{loops.DuplicatesRemoved} removed"
        });

        return Task.FromResult(new OperationOutcome { Result = result });
    }

    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static (double Length, double Width) MinimumBox(IReadOnlyList<Point2> points)
    {
        var hull = Hull(points);
        var bestArea = double.MaxValue;
        var best = (Length: 0.0, Width: 0.0);

        for (var i = 0; i < hull.Count; i++)
        {
            var a = hull[i];
            var b = hull[(i + 1) % hull.Count];
            var size = a.DistanceTo(b);
            if (size < 1e-9)
            {
                continue;
            }

            var ux = (b.X - a.X) / size;
            var uy = (b.Y - a.Y) / size;
            double minU = double.MaxValue, maxU = double.MinValue;
            double minV = double.MaxValue, maxV = double.MinValue;

            foreach (var p in hull)
            {
                var u = p.X * ux + p.Y * uy;
                var v = p.Y * ux - p.X * uy;
                minU = Math.Min(minU, u);
                maxU = Math.Max(maxU, u);
                minV = Math.Min(minV, v);
                maxV = Math.Max(maxV, v);
            }

            var first = maxU - minU;
            var second = maxV - minV;
            if (first * second < bestArea)
            {
                bestArea = first * second;
                best = (Math.Max(first, second), Math.Min(first, second));
            }
        }

        return best;
    }

    private static List<Point2> Hull(IReadOnlyList<Point2> points)
    {
        var sorted = points.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        if (sorted.Count < 3)
        {
            return sorted;
        }

        static double Cross(Point2 o, Point2 a, Point2 b) =>
            (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

        var hull = new List<Point2>();

        foreach (var pass in new[] { sorted, Enumerable.Reverse(sorted).ToList() })
        {
            var start = hull.Count;
            foreach (var point in pass)
            {
                while (hull.Count >= start + 2 && Cross(hull[^2], hull[^1], point) <= 0)
                {
                    hull.RemoveAt(hull.Count - 1);
                }

                hull.Add(point);
            }

            hull.RemoveAt(hull.Count - 1);
        }

        return hull;
    }

    private sealed class Group
    {
        public Group(Signature signature, Region region)
        {
            Signature = signature;
            Region = region;
        }

        public Signature Signature { get; }
        public Region Region { get; }
        public int Quantity { get; set; } = 1;
    }

    private sealed class Signature
    {
        private readonly List<double> _lengths = new();
        private readonly List<double> _areas = new();
        private readonly List<double> _moments = new();

        public static Signature From(Region region)
        {
            var signature = new Signature();
            var outer = region.Outer;
            var center = outer.Centroid;

            signature._areas.Add(outer.Area);
            signature._lengths.Add(outer.Perimeter);
            signature._lengths.Add(outer.Outline.Max(p => p.DistanceTo(center)));

            var (minor, major) = PrincipalMoments(outer.Outline, center);
            signature._moments.Add(minor);
            signature._moments.Add(major);

            var holes = region.Holes
                .OrderBy(h => Math.Round(h.Area, 1))
                .ThenBy(h => Math.Round(h.Centroid.DistanceTo(center), 1))
                .ToList();

            foreach (var hole in holes)
            {
                signature._areas.Add(hole.Area);
                signature._lengths.Add(hole.Perimeter);
            }

            signature._lengths.AddRange(holes.Select(h => h.Centroid.DistanceTo(center)).OrderBy(d => d));

            var spacing = new List<double>();
            for (var i = 0; i < holes.Count && holes.Count <= 200; i++)
            {
                for (var j = i + 1; j < holes.Count; j++)
                {
                    spacing.Add(holes[i].Centroid.DistanceTo(holes[j].Centroid));
                }
            }

            signature._lengths.AddRange(spacing.OrderBy(d => d));
            return signature;
        }

        public bool Matches(Signature other) =>
            Close(_areas, other._areas, LengthFloorMm)
            && Close(_lengths, other._lengths, LengthFloorMm)
            && Close(_moments, other._moments, LengthFloorMm);

        private static bool Close(List<double> first, List<double> second, double floor)
        {
            if (first.Count != second.Count)
            {
                return false;
            }

            for (var i = 0; i < first.Count; i++)
            {
                var limit = Math.Max(floor, Math.Abs(first[i]) * RelativeTolerance);
                if (Math.Abs(first[i] - second[i]) > limit)
                {
                    return false;
                }
            }

            return true;
        }

        private static (double Minor, double Major) PrincipalMoments(IReadOnlyList<Point2> outline, Point2 center)
        {
            double xx = 0, yy = 0, xy = 0;

            for (var i = 0; i < outline.Count; i++)
            {
                var a = outline[i];
                var b = outline[(i + 1) % outline.Count];
                var ax = a.X - center.X;
                var ay = a.Y - center.Y;
                var bx = b.X - center.X;
                var by = b.Y - center.Y;
                var cross = ax * by - bx * ay;

                xx += (ay * ay + ay * by + by * by) * cross / 12;
                yy += (ax * ax + ax * bx + bx * bx) * cross / 12;
                xy += (ax * by + 2 * ax * ay + 2 * bx * by + bx * ay) * cross / 24;
            }

            var sign = xx + yy < 0 ? -1.0 : 1.0;
            xx *= sign;
            yy *= sign;
            xy *= sign;

            var mean = (xx + yy) / 2;
            var spread = Math.Sqrt((xx - yy) * (xx - yy) / 4 + xy * xy);
            return (mean - spread, mean + spread);
        }
    }
}
