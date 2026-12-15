namespace CadToCode.Business.Geometry;

public readonly record struct Point2(double X, double Y)
{
    public double DistanceTo(Point2 other)
    {
        var dx = other.X - X;
        var dy = other.Y - Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

public readonly record struct PolyVertex(Point2 Point, double Bulge);

public abstract record CadEntity(string Layer);

public sealed record LineEntity(string Layer, Point2 Start, Point2 End) : CadEntity(Layer);

public sealed record ArcEntity(string Layer, Point2 Center, double Radius, double StartAngle, double SweepAngle)
    : CadEntity(Layer)
{
    public Point2 Start => PointAt(StartAngle);

    public Point2 End => PointAt(StartAngle + SweepAngle);

    public double Bulge => Math.Tan(SweepAngle / 4.0);

    public Point2 PointAt(double angle) =>
        new(Center.X + Radius * Math.Cos(angle), Center.Y + Radius * Math.Sin(angle));
}

public sealed record CircleEntity(string Layer, Point2 Center, double Radius) : CadEntity(Layer);

public sealed record PolylineEntity(string Layer, IReadOnlyList<PolyVertex> Vertices, bool IsClosed)
    : CadEntity(Layer);

public sealed record TextEntity(string Layer, Point2 Position, string Value, double Height) : CadEntity(Layer);

public sealed class CadDocument
{
    public List<CadEntity> Entities { get; } = new();

    public SortedSet<string> Layers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, int> Skipped { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Warnings { get; } = new();

    public TolerancePolicy Tolerance { get; set; } = TolerancePolicy.FromExtents(0, 0);

    public void Add(CadEntity entity)
    {
        Entities.Add(entity);
        Layers.Add(entity.Layer);
    }

    public void Skip(string typeName)
    {
        Skipped[typeName] = Skipped.TryGetValue(typeName, out var count) ? count + 1 : 1;
    }
}