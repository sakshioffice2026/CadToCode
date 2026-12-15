namespace CadToCode.Business.Geometry;

public sealed class Loop
{
    private const double ArcStep = Math.PI / 36.0;

    public Loop(string layer, IReadOnlyList<PolyVertex> vertices)
    {
        Layer = layer;
        Vertices = vertices;
        Measure();
    }

    public string Layer { get; }
    public IReadOnlyList<PolyVertex> Vertices { get; }
    public double Area { get; private set; }
    public double Perimeter { get; private set; }
    public Point2 Centroid { get; private set; }
    public IReadOnlyList<Point2> Outline { get; private set; } = Array.Empty<Point2>();
    public double MinX { get; private set; }
    public double MinY { get; private set; }
    public double MaxX { get; private set; }
    public double MaxY { get; private set; }

    public bool Contains(Point2 point)
    {
        if (point.X < MinX || point.X > MaxX || point.Y < MinY || point.Y > MaxY)
        {
            return false;
        }

        var inside = false;
        for (int i = 0, j = Outline.Count - 1; i < Outline.Count; j = i++)
        {
            var a = Outline[i];
            var b = Outline[j];
            if ((a.Y > point.Y) != (b.Y > point.Y)
                && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private void Measure()
    {
        double area = 0, momentX = 0, momentY = 0, perimeter = 0;
        var outline = new List<Point2>();
        var origin = Vertices[0].Point;

        for (var i = 0; i < Vertices.Count; i++)
        {
            var current = Vertices[i];
            var p = new Point2(current.Point.X - origin.X, current.Point.Y - origin.Y);
            var nextPoint = Vertices[(i + 1) % Vertices.Count].Point;
            var q = new Point2(nextPoint.X - origin.X, nextPoint.Y - origin.Y);

            var cross = p.X * q.Y - q.X * p.Y;
            area += cross / 2;
            momentX += (p.X + q.X) * cross / 6;
            momentY += (p.Y + q.Y) * cross / 6;
            outline.Add(current.Point);

            var chord = p.DistanceTo(q);
            var bulge = current.Bulge;

            if (Math.Abs(bulge) < 1e-9 || chord < 1e-12)
            {
                perimeter += chord;
                continue;
            }

            var theta = 4 * Math.Atan(bulge);
            var radius = chord * (1 + bulge * bulge) / (4 * Math.Abs(bulge));
            var dx = (q.X - p.X) / chord;
            var dy = (q.Y - p.Y) / chord;
            var offset = chord * (1 - bulge * bulge) / (4 * bulge);
            var center = new Point2((p.X + q.X) / 2 - dy * offset, (p.Y + q.Y) / 2 + dx * offset);

            perimeter += radius * Math.Abs(theta);

            var segmentArea = radius * radius / 2 * (theta - Math.Sin(theta));
            var half = Math.Abs(theta) / 2;
            var denominator = 3 * (Math.Abs(theta) - Math.Sin(Math.Abs(theta)));
            var distance = 4 * radius * Math.Pow(Math.Sin(half), 3) / denominator;
            var sign = Math.Sign(bulge);

            area += segmentArea;
            momentX += segmentArea * (center.X + dy * sign * distance);
            momentY += segmentArea * (center.Y - dx * sign * distance);

            var start = Math.Atan2(p.Y - center.Y, p.X - center.X);
            var steps = Math.Max(2, (int)Math.Ceiling(Math.Abs(theta) / ArcStep));
            for (var k = 1; k < steps; k++)
            {
                var angle = start + theta * k / steps;
                outline.Add(new Point2(
                    origin.X + center.X + radius * Math.Cos(angle),
                    origin.Y + center.Y + radius * Math.Sin(angle)));
            }
        }

        Area = Math.Abs(area);
        Perimeter = perimeter;
        Centroid = Math.Abs(area) > 1e-12
            ? new Point2(origin.X + momentX / area, origin.Y + momentY / area)
            : origin;
        Outline = outline;
        MinX = outline.Min(p => p.X);
        MinY = outline.Min(p => p.Y);
        MaxX = outline.Max(p => p.X);
        MaxY = outline.Max(p => p.Y);
    }
}

public sealed record Region(Loop Outer, IReadOnlyList<Loop> Holes)
{
    public double NetArea => Outer.Area - Holes.Sum(h => h.Area);
}

public sealed class LoopResult
{
    public List<Region> Regions { get; } = new();
    public int DuplicatesRemoved { get; set; }
    public int OpenEdges { get; set; }
    public int BranchedOutlines { get; set; }
}

public static class LoopBuilder
{
    private const double MinimumJoinMm = 0.01;

    private sealed record Edge(int From, int To, double Bulge, string Layer);

    public static LoopResult Build(CadDocument document, CancellationToken cancellationToken = default)
    {
        var result = new LoopResult();
        var tolerance = Math.Max(document.Tolerance.Distance, MinimumJoinMm);
        var nodes = new NodeIndex(tolerance);
        var edges = new List<Edge>();
        var edgeKeys = new HashSet<(int, int, long)>();
        var loops = new List<Loop>();

        void AddEdge(Point2 start, Point2 end, double bulge, string layer)
        {
            var from = nodes.Find(start);
            var to = nodes.Find(end);
            if (from == to)
            {
                return;
            }

            var directed = from < to ? bulge : -bulge;
            var key = (Math.Min(from, to), Math.Max(from, to), (long)Math.Round(directed * 10_000));
            if (!edgeKeys.Add(key))
            {
                result.DuplicatesRemoved++;
                return;
            }

            edges.Add(new Edge(from, to, bulge, layer));
        }

        foreach (var entity in document.Entities)
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (entity)
            {
                case LineEntity line:
                    AddEdge(line.Start, line.End, 0, line.Layer);
                    break;

                case CircleEntity circle when circle.Radius > tolerance:
                    loops.Add(FromCircle(circle.Layer, circle.Center, circle.Radius));
                    break;

                case ArcEntity arc when arc.SweepAngle >= 2 * Math.PI - 1e-6:
                    loops.Add(FromCircle(arc.Layer, arc.Center, arc.Radius));
                    break;

                case ArcEntity arc:
                    AddEdge(arc.Start, arc.End, arc.Bulge, arc.Layer);
                    break;

                case PolylineEntity polyline when polyline.IsClosed:
                    loops.Add(new Loop(polyline.Layer, polyline.Vertices));
                    break;

                case PolylineEntity polyline:
                    for (var i = 0; i + 1 < polyline.Vertices.Count; i++)
                    {
                        AddEdge(polyline.Vertices[i].Point, polyline.Vertices[i + 1].Point,
                            polyline.Vertices[i].Bulge, polyline.Layer);
                    }

                    break;
            }
        }

        JoinEdges(edges, nodes, loops, result, cancellationToken);
        Nest(RemoveDuplicates(loops, tolerance, result), result, cancellationToken);
        return result;
    }

    private static Loop FromCircle(string layer, Point2 center, double radius) => new(layer, new[]
    {
        new PolyVertex(new Point2(center.X - radius, center.Y), 1),
        new PolyVertex(new Point2(center.X + radius, center.Y), 1)
    });

    private static void JoinEdges(List<Edge> edges, NodeIndex nodes, List<Loop> loops, LoopResult result, CancellationToken cancellationToken)
    {
        var adjacency = new List<int>[nodes.Points.Count];
        for (var i = 0; i < adjacency.Length; i++)
        {
            adjacency[i] = new List<int>();
        }

        for (var i = 0; i < edges.Count; i++)
        {
            adjacency[edges[i].From].Add(i);
            adjacency[edges[i].To].Add(i);
        }

        var used = new bool[edges.Count];
        var dangling = new Queue<int>(Enumerable.Range(0, adjacency.Length).Where(n => adjacency[n].Count == 1));

        while (dangling.Count > 0)
        {
            var node = dangling.Dequeue();
            if (adjacency[node].Count != 1)
            {
                continue;
            }

            var index = adjacency[node][0];
            var other = edges[index].From == node ? edges[index].To : edges[index].From;
            used[index] = true;
            result.OpenEdges++;
            adjacency[node].Clear();
            adjacency[other].Remove(index);

            if (adjacency[other].Count == 1)
            {
                dangling.Enqueue(other);
            }
        }

        for (var first = 0; first < edges.Count; first++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (used[first])
            {
                continue;
            }

            var component = new List<int>();
            var branched = false;
            var pending = new Stack<int>();
            pending.Push(first);
            used[first] = true;

            while (pending.Count > 0)
            {
                var index = pending.Pop();
                component.Add(index);

                foreach (var node in new[] { edges[index].From, edges[index].To })
                {
                    branched |= adjacency[node].Count > 2;
                    foreach (var next in adjacency[node])
                    {
                        if (!used[next])
                        {
                            used[next] = true;
                            pending.Push(next);
                        }
                    }
                }
            }

            if (branched)
            {
                result.BranchedOutlines++;
                continue;
            }

            var vertices = new List<PolyVertex>(component.Count);
            var current = first;
            var at = edges[first].From;

            do
            {
                var edge = edges[current];
                var forward = edge.From == at;
                vertices.Add(new PolyVertex(nodes.Points[at], forward ? edge.Bulge : -edge.Bulge));
                at = forward ? edge.To : edge.From;
                current = adjacency[at][0] == current ? adjacency[at][1] : adjacency[at][0];
            }
            while (current != first && vertices.Count < component.Count);

            loops.Add(new Loop(edges[first].Layer, vertices));
        }
    }

    private static List<Loop> RemoveDuplicates(List<Loop> loops, double tolerance, LoopResult result)
    {
        var unique = new List<Loop>();

        foreach (var loop in loops.Where(l => l.Area > tolerance * tolerance).OrderByDescending(l => l.Area))
        {
            var duplicate = false;
            for (var i = unique.Count - 1; i >= 0; i--)
            {
                var other = unique[i];
                if (other.Area - loop.Area > tolerance * loop.Perimeter)
                {
                    break;
                }

                if (Math.Abs(other.Perimeter - loop.Perimeter) <= tolerance * 2
                    && other.Centroid.DistanceTo(loop.Centroid) <= tolerance
                    && Math.Abs(other.MinX - loop.MinX) <= tolerance
                    && Math.Abs(other.MinY - loop.MinY) <= tolerance)
                {
                    duplicate = true;
                    break;
                }
            }

            if (duplicate)
            {
                result.DuplicatesRemoved++;
            }
            else
            {
                unique.Add(loop);
            }
        }

        return unique;
    }

    private static void Nest(List<Loop> loops, LoopResult result, CancellationToken cancellationToken)
    {
        var parents = new int[loops.Count];
        var depths = new int[loops.Count];

        for (var i = 0; i < loops.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            parents[i] = -1;
            var probe = loops[i].Outline[0];

            for (var j = i - 1; j >= 0; j--)
            {
                if (loops[j].Contains(probe))
                {
                    parents[i] = j;
                    depths[i] = depths[j] + 1;
                    break;
                }
            }
        }

        var holes = Enumerable.Range(0, loops.Count)
            .Where(i => depths[i] % 2 == 1)
            .ToLookup(i => parents[i], i => loops[i]);

        for (var i = 0; i < loops.Count; i++)
        {
            if (depths[i] % 2 == 0)
            {
                result.Regions.Add(new Region(loops[i], holes[i].ToList()));
            }
        }
    }

    private sealed class NodeIndex
    {
        private readonly double _tolerance;
        private readonly Dictionary<(long, long), List<int>> _cells = new();

        public NodeIndex(double tolerance)
        {
            _tolerance = tolerance;
        }

        public List<Point2> Points { get; } = new();

        public int Find(Point2 point)
        {
            var x = (long)Math.Floor(point.X / _tolerance);
            var y = (long)Math.Floor(point.Y / _tolerance);

            for (var dx = -1; dx <= 1; dx++)
            {
                for (var dy = -1; dy <= 1; dy++)
                {
                    if (!_cells.TryGetValue((x + dx, y + dy), out var cell))
                    {
                        continue;
                    }

                    foreach (var index in cell)
                    {
                        if (Points[index].DistanceTo(point) <= _tolerance)
                        {
                            return index;
                        }
                    }
                }
            }

            if (!_cells.TryGetValue((x, y), out var own))
            {
                _cells[(x, y)] = own = new List<int>();
            }

            Points.Add(point);
            own.Add(Points.Count - 1);
            return Points.Count - 1;
        }
    }
}
