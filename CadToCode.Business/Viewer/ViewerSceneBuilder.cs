using CadToCode.Business.Geometry;

namespace CadToCode.Business.Viewer;

public sealed class ViewerSceneBuilder
{
    private const int MaxCurveSegments = 256;

    public ViewerScene Build(CadDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var primitives = new List<ViewerPrimitive>(document.Entities.Count);
        var bounds = new BoundsAccumulator();

        foreach (var entity in document.Entities)
        {
            switch (entity)
            {
                case LineEntity line:
                    primitives.Add(new ViewerPrimitive
                    {
                        Type = "line",
                        Layer = line.Layer,
                        Points = new[] { ToPoint(line.Start), ToPoint(line.End) }
                    });
                    bounds.Include(line.Start);
                    bounds.Include(line.End);
                    break;

                case ArcEntity arc:
                    var arcPoints = SampleArc(arc.Center, arc.Radius, arc.StartAngle, arc.SweepAngle);
                    primitives.Add(new ViewerPrimitive
                    {
                        Type = "arc",
                        Layer = arc.Layer,
                        Points = arcPoints.Select(ToPoint).ToArray(),
                        IsClosed = false
                    });
                    foreach (var point in arcPoints)
                    {
                        bounds.Include(point);
                    }
                    break;

                case CircleEntity circle:
                    var circlePoints = SampleArc(
                        circle.Center,
                        circle.Radius,
                        0,
                        Math.PI * 2);

                    if (circlePoints.Length > 1)
                    {
                        circlePoints = circlePoints[..^1];
                    }

                    primitives.Add(new ViewerPrimitive
                    {
                        Type = "circle",
                        Layer = circle.Layer,
                        Points = circlePoints.Select(ToPoint).ToArray(),
                        IsClosed = true
                    });
                    bounds.Include(circle.Center, circle.Radius);
                    break;

                case PolylineEntity polyline:
                    var polylinePoints = SamplePolyline(polyline);
                    primitives.Add(new ViewerPrimitive
                    {
                        Type = "polyline",
                        Layer = polyline.Layer,
                        Points = polylinePoints.Select(ToPoint).ToArray(),
                        IsClosed = polyline.IsClosed
                    });
                    foreach (var point in polylinePoints)
                    {
                        bounds.Include(point);
                    }
                    break;

                case TextEntity text:
                    primitives.Add(new ViewerPrimitive
                    {
                        Type = "text",
                        Layer = text.Layer,
                        Points = new[] { ToPoint(text.Position) },
                        Text = text.Value,
                        TextHeight = text.Height
                    });
                    bounds.Include(text.Position);
                    break;
            }
        }

        return new ViewerScene
        {
            EntityCount = document.Entities.Count,
            Layers = document.Layers.ToArray(),
            Primitives = primitives,
            Bounds = bounds.ToBounds(),
            Warnings = document.Warnings.ToArray()
        };
    }

    private static ViewerPoint ToPoint(Point2 point) =>
        new(point.X, point.Y);

    private static Point2[] SampleArc(
        Point2 center,
        double radius,
        double startAngle,
        double sweepAngle)
    {
        if (!double.IsFinite(radius) || radius <= 0)
        {
            return Array.Empty<Point2>();
        }

        var segments = Math.Clamp(
            (int)Math.Ceiling(Math.Abs(sweepAngle) / (Math.PI / 36)),
            2,
            MaxCurveSegments);

        var points = new Point2[segments + 1];

        for (var i = 0; i <= segments; i++)
        {
            var angle = startAngle + sweepAngle * i / segments;
            points[i] = new Point2(
                center.X + radius * Math.Cos(angle),
                center.Y + radius * Math.Sin(angle));
        }

        return points;
    }

    private static Point2[] SamplePolyline(PolylineEntity polyline)
    {
        if (polyline.Vertices.Count < 2)
        {
            return polyline.Vertices.Select(v => v.Point).ToArray();
        }

        var points = new List<Point2>();

        for (var i = 0; i < polyline.Vertices.Count; i++)
        {
            var current = polyline.Vertices[i];
            points.Add(current.Point);

            var hasNext = i < polyline.Vertices.Count - 1 || polyline.IsClosed;
            if (!hasNext || Math.Abs(current.Bulge) < 1e-9)
            {
                continue;
            }

            var next = polyline.Vertices[(i + 1) % polyline.Vertices.Count].Point;
            var dx = next.X - current.Point.X;
            var dy = next.Y - current.Point.Y;
            var chord = Math.Sqrt(dx * dx + dy * dy);

            if (chord < 1e-12)
            {
                continue;
            }

            var sweep = 4 * Math.Atan(current.Bulge);
            var offset = chord * (1 - current.Bulge * current.Bulge)
                         / (4 * current.Bulge);

            var center = new Point2(
                (current.Point.X + next.X) / 2 - dy / chord * offset,
                (current.Point.Y + next.Y) / 2 + dx / chord * offset);

            var radius = center.DistanceTo(current.Point);
            var start = Math.Atan2(
                current.Point.Y - center.Y,
                current.Point.X - center.X);

            var arcPoints = SampleArc(center, radius, start, sweep);

            for (var j = 1; j < arcPoints.Length - 1; j++)
            {
                points.Add(arcPoints[j]);
            }
        }

        return points.ToArray();
    }

    private sealed class BoundsAccumulator
    {
        private double _minX = double.PositiveInfinity;
        private double _minY = double.PositiveInfinity;
        private double _maxX = double.NegativeInfinity;
        private double _maxY = double.NegativeInfinity;

        public void Include(Point2 point, double radius = 0)
        {
            _minX = Math.Min(_minX, point.X - radius);
            _minY = Math.Min(_minY, point.Y - radius);
            _maxX = Math.Max(_maxX, point.X + radius);
            _maxY = Math.Max(_maxY, point.Y + radius);
        }

        public ViewerBounds ToBounds()
        {
            if (!double.IsFinite(_minX))
            {
                return new ViewerBounds(0, 0, 0, 0);
            }

            return new ViewerBounds(_minX, _minY, _maxX, _maxY);
        }
    }
}

public sealed class ViewerScene
{
    public int EntityCount { get; init; }
    public IReadOnlyList<string> Layers { get; init; } = Array.Empty<string>();
    public IReadOnlyList<ViewerPrimitive> Primitives { get; init; } = Array.Empty<ViewerPrimitive>();
    public ViewerBounds Bounds { get; init; } = new(0, 0, 0, 0);
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

public sealed class ViewerPrimitive
{
    public string Type { get; init; } = string.Empty;
    public string Layer { get; init; } = string.Empty;
    public IReadOnlyList<ViewerPoint> Points { get; init; } = Array.Empty<ViewerPoint>();
    public bool IsClosed { get; init; }
    public string? Text { get; init; }
    public double? TextHeight { get; init; }
}

public readonly record struct ViewerPoint(double X, double Y);

public readonly record struct ViewerBounds(
    double MinX,
    double MinY,
    double MaxX,
    double MaxY)
{
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
}