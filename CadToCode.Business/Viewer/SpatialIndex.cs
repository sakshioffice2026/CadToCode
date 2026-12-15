namespace CadToCode.Business.Viewer;

public sealed class SpatialIndex
{
    private const int MaximumCellsPerPrimitive = 10_000;

    private readonly ViewerScene _scene;
    private readonly Dictionary<(int X, int Y), List<int>> _cells = new();
    private readonly List<int> _globalItems = new();
    private readonly double _cellSize;
    private readonly double _originX;
    private readonly double _originY;

    public SpatialIndex(ViewerScene scene)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));

        var bounds = scene.Bounds;
        _originX = bounds.MinX;
        _originY = bounds.MinY;

        var extent = Math.Max(bounds.Width, bounds.Height);
        var estimatedCellCount = Math.Max(1, Math.Sqrt(scene.Primitives.Count));

        _cellSize = extent > 0 && double.IsFinite(extent)
            ? Math.Max(extent / estimatedCellCount, 1e-6)
            : 1;

        for (var i = 0; i < scene.Primitives.Count; i++)
        {
            IndexPrimitive(i, scene.Primitives[i]);
        }
    }

    public IReadOnlyList<ViewerPrimitive> Query(ViewerBounds bounds)
    {
        if (!IsValid(bounds))
        {
            return Array.Empty<ViewerPrimitive>();
        }

        var candidates = new HashSet<int>(_globalItems);
        var minCell = ToCell(bounds.MinX, bounds.MinY);
        var maxCell = ToCell(bounds.MaxX, bounds.MaxY);

        var cellCount = (long)(maxCell.X - minCell.X + 1)
                        * (maxCell.Y - minCell.Y + 1);

        if (cellCount > MaximumCellsPerPrimitive)
        {
            return _scene.Primitives
                .Where((primitive, index) =>
                    candidates.Contains(index)
                    || Intersects(GetBounds(primitive), bounds))
                .ToArray();
        }

        for (var x = minCell.X; x <= maxCell.X; x++)
        {
            for (var y = minCell.Y; y <= maxCell.Y; y++)
            {
                if (_cells.TryGetValue((x, y), out var indexes))
                {
                    foreach (var index in indexes)
                    {
                        candidates.Add(index);
                    }
                }
            }
        }

        return candidates
            .Where(index => Intersects(GetBounds(_scene.Primitives[index]), bounds))
            .OrderBy(index => index)
            .Select(index => _scene.Primitives[index])
            .ToArray();
    }

    public IReadOnlyList<ViewerPrimitive> QueryNearest(
        ViewerPoint point,
        double radius,
        int maximumResults = 20)
    {
        if (!double.IsFinite(point.X)
            || !double.IsFinite(point.Y)
            || !double.IsFinite(radius)
            || radius < 0
            || maximumResults <= 0)
        {
            return Array.Empty<ViewerPrimitive>();
        }

        var candidates = Query(new ViewerBounds(
            point.X - radius,
            point.Y - radius,
            point.X + radius,
            point.Y + radius));

        return candidates
            .Select(primitive => new
            {
                Primitive = primitive,
                Distance = DistanceToPrimitive(point, primitive)
            })
            .Where(item => item.Distance <= radius)
            .OrderBy(item => item.Distance)
            .ThenBy(item => item.Primitive.Layer, StringComparer.OrdinalIgnoreCase)
            .Take(maximumResults)
            .Select(item => item.Primitive)
            .ToArray();
    }

    private void IndexPrimitive(int index, ViewerPrimitive primitive)
    {
        var bounds = GetBounds(primitive);

        if (!IsValid(bounds))
        {
            return;
        }

        var minCell = ToCell(bounds.MinX, bounds.MinY);
        var maxCell = ToCell(bounds.MaxX, bounds.MaxY);

        var cellCount = (long)(maxCell.X - minCell.X + 1)
                        * (maxCell.Y - minCell.Y + 1);

        if (cellCount > MaximumCellsPerPrimitive)
        {
            _globalItems.Add(index);
            return;
        }

        for (var x = minCell.X; x <= maxCell.X; x++)
        {
            for (var y = minCell.Y; y <= maxCell.Y; y++)
            {
                if (!_cells.TryGetValue((x, y), out var indexes))
                {
                    indexes = new List<int>();
                    _cells[(x, y)] = indexes;
                }

                indexes.Add(index);
            }
        }
    }

    private (int X, int Y) ToCell(double x, double y)
    {
        return (
            (int)Math.Floor((x - _originX) / _cellSize),
            (int)Math.Floor((y - _originY) / _cellSize));
    }

    private static ViewerBounds GetBounds(ViewerPrimitive primitive)
    {
        if (primitive.Points.Count == 0)
        {
            return new ViewerBounds(
                double.PositiveInfinity,
                double.PositiveInfinity,
                double.NegativeInfinity,
                double.NegativeInfinity);
        }

        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;

        foreach (var point in primitive.Points)
        {
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            {
                continue;
            }

            minX = Math.Min(minX, point.X);
            minY = Math.Min(minY, point.Y);
            maxX = Math.Max(maxX, point.X);
            maxY = Math.Max(maxY, point.Y);
        }

        return new ViewerBounds(minX, minY, maxX, maxY);
    }

    private static bool IsValid(ViewerBounds bounds) =>
        double.IsFinite(bounds.MinX)
        && double.IsFinite(bounds.MinY)
        && double.IsFinite(bounds.MaxX)
        && double.IsFinite(bounds.MaxY)
        && bounds.MinX <= bounds.MaxX
        && bounds.MinY <= bounds.MaxY;

    private static bool Intersects(ViewerBounds first, ViewerBounds second)
    {
        return IsValid(first)
               && first.MinX <= second.MaxX
               && first.MaxX >= second.MinX
               && first.MinY <= second.MaxY
               && first.MaxY >= second.MinY;
    }

    private static double DistanceToPrimitive(ViewerPoint point, ViewerPrimitive primitive)
    {
        if (primitive.Points.Count == 0)
        {
            return double.PositiveInfinity;
        }

        if (primitive.Points.Count == 1)
        {
            return Distance(point, primitive.Points[0]);
        }

        var minimum = double.PositiveInfinity;

        for (var i = 1; i < primitive.Points.Count; i++)
        {
            minimum = Math.Min(
                minimum,
                DistanceToSegment(point, primitive.Points[i - 1], primitive.Points[i]));
        }

        if (primitive.IsClosed && primitive.Points.Count > 2)
        {
            minimum = Math.Min(
                minimum,
                DistanceToSegment(point, primitive.Points[^1], primitive.Points[0]));
        }

        return minimum;
    }

    private static double DistanceToSegment(
        ViewerPoint point,
        ViewerPoint start,
        ViewerPoint end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var lengthSquared = dx * dx + dy * dy;

        if (lengthSquared <= 1e-20)
        {
            return Distance(point, start);
        }

        var projection = ((point.X - start.X) * dx
                          + (point.Y - start.Y) * dy) / lengthSquared;

        projection = Math.Clamp(projection, 0, 1);

        var closest = new ViewerPoint(
            start.X + projection * dx,
            start.Y + projection * dy);

        return Distance(point, closest);
    }

    private static double Distance(ViewerPoint first, ViewerPoint second)
    {
        var dx = first.X - second.X;
        var dy = first.Y - second.Y;

        return Math.Sqrt(dx * dx + dy * dy);
    }
}