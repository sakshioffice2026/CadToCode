using CadToCode.Business.Geometry;

namespace CadToCode.Business.Viewer;

public enum SnapKind
{
    Endpoint,
    Midpoint,
    Center,
    Intersection,
    Nearest
}

[Flags]
public enum SnapModes
{
    None = 0,
    Endpoint = 1,
    Midpoint = 2,
    Center = 4,
    Intersection = 8,
    Nearest = 16,
    All = Endpoint | Midpoint | Center | Intersection | Nearest
}

public sealed record SnapResult(
    Point2 Point,
    SnapKind Kind,
    double Distance,
    string Layer);

public sealed class SnapService
{
    private const double Epsilon = 1e-9;

    public SnapResult? FindSnap(
        CadDocument document,
        Point2 cursor,
        double tolerance,
        SnapModes modes = SnapModes.All)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (!double.IsFinite(cursor.X) ||
            !double.IsFinite(cursor.Y))
        {
            throw new ArgumentOutOfRangeException(nameof(cursor));
        }

        if (!double.IsFinite(tolerance) || tolerance < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tolerance));
        }

        if (modes == SnapModes.None)
            return null;

        var candidates = new List<SnapResult>();
        var segments = new List<Segment>();

        foreach (var entity in document.Entities)
        {
            switch (entity)
            {
                case LineEntity line:
                    AddLine(line, cursor, tolerance, modes, candidates, segments);
                    break;

                case ArcEntity arc:
                    AddArc(arc, cursor, tolerance, modes, candidates, segments);
                    break;

                case CircleEntity circle:
                    AddCircle(circle, cursor, tolerance, modes, candidates);

                    if (modes.HasFlag(SnapModes.Intersection))
                    {
                        AddCircleSegments(circle, segments);
                    }

                    break;

                case PolylineEntity polyline:
                    foreach (var part in ExpandPolyline(polyline))
                    {
                        if (part is LineEntity partLine)
                        {
                            AddLine(partLine, cursor, tolerance, modes, candidates, segments);
                        }
                        else if (part is ArcEntity partArc)
                        {
                            AddArc(partArc, cursor, tolerance, modes, candidates, segments);
                        }
                    }

                    break;
            }

            if (modes.HasFlag(SnapModes.Intersection))
            {
                AddIntersections(segments, cursor, tolerance, candidates);
            }

            return candidates
                .Where(candidate => candidate.Distance <= tolerance)
                .OrderBy(candidate => candidate.Distance)
                .ThenBy(candidate => Priority(candidate.Kind))
                .FirstOrDefault();
        }
    }
    private static void AddLine(
        LineEntity line,
        Point2 cursor,
        double tolerance,
        SnapModes modes,
        ICollection<SnapResult> candidates,
        ICollection<Segment> segments)
    {
        var start = line.Start;
        var end = line.End;

        segments.Add(new Segment(start, end, line.Layer));

        if (modes.HasFlag(SnapModes.Endpoint))
        {
            AddCandidate(start, SnapKind.Endpoint, line.Layer, cursor, tolerance, candidates);
            AddCandidate(end, SnapKind.Endpoint, line.Layer, cursor, tolerance, candidates);
        }

        if (modes.HasFlag(SnapModes.Midpoint))
        {
            AddCandidate(
                Midpoint(start, end),
                SnapKind.Midpoint,
                line.Layer,
                cursor,
                tolerance,
                candidates);
        }

        if (modes.HasFlag(SnapModes.Nearest))
        {
            AddCandidate(
                ClosestPointOnSegment(cursor, start, end),
                SnapKind.Nearest,
                line.Layer,
                cursor,
                tolerance,
                candidates);
        }
    }

    private static void AddArc(
        ArcEntity arc,
        Point2 cursor,
        double tolerance,
        SnapModes modes,
        ICollection<SnapResult> candidates,
        ICollection<Segment> segments)
    {
        var start = arc.Start;
        var end = arc.End;
        var middle = arc.PointAt(arc.StartAngle + arc.SweepAngle / 2d);

        if (modes.HasFlag(SnapModes.Endpoint))
        {
            AddCandidate(start, SnapKind.Endpoint, arc.Layer, cursor, tolerance, candidates);
            AddCandidate(end, SnapKind.Endpoint, arc.Layer, cursor, tolerance, candidates);
        }

        if (modes.HasFlag(SnapModes.Midpoint))
        {
            AddCandidate(middle, SnapKind.Midpoint, arc.Layer, cursor, tolerance, candidates);
        }

        if (modes.HasFlag(SnapModes.Nearest) ||
            modes.HasFlag(SnapModes.Intersection))
        {
            var points = SampleArc(arc);

            for (var i = 0; i < points.Count - 1; i++)
            {
                var segment = new Segment(points[i], points[i + 1], arc.Layer);
                segments.Add(segment);

                if (modes.HasFlag(SnapModes.Nearest))
                {
                    AddCandidate(
                        ClosestPointOnSegment(cursor, segment.Start, segment.End),
                        SnapKind.Nearest,
                        arc.Layer,
                        cursor,
                        tolerance,
                        candidates);
                }
            }
        }
    }
    private static void AddCircleSegments(
    CircleEntity circle,
    ICollection<Segment> segments)
    {
        const int count = 72;

        if (!double.IsFinite(circle.Radius) || circle.Radius <= 0)
        {
            return;
        }

        var previous = new Point2(circle.Center.X + circle.Radius, circle.Center.Y);

        for (var i = 1; i <= count; i++)
        {
            var angle = Math.PI * 2d * i / count;
            var next = new Point2(
                circle.Center.X + circle.Radius * Math.Cos(angle),
                circle.Center.Y + circle.Radius * Math.Sin(angle));

            segments.Add(new Segment(previous, next, circle.Layer));
            previous = next;
        }
    }

    private static IEnumerable<CadEntity> ExpandPolyline(PolylineEntity polyline)
    {
        var vertices = polyline.Vertices;
        var count = vertices.Count;

        if (count < 2)
        {
            yield break;
        }

        var last = polyline.IsClosed ? count : count - 1;

        for (var i = 0; i < last; i++)
        {
            var current = vertices[i];
            var next = vertices[(i + 1) % count];

            if (Math.Abs(current.Bulge) < 1e-9)
            {
                yield return new LineEntity(polyline.Layer, current.Point, next.Point);
                continue;
            }

            var dx = next.Point.X - current.Point.X;
            var dy = next.Point.Y - current.Point.Y;
            var chord = Math.Sqrt(dx * dx + dy * dy);

            if (chord < 1e-12)
            {
                continue;
            }

            var sweep = 4d * Math.Atan(current.Bulge);
            var offset = chord * (1d - current.Bulge * current.Bulge)
                         / (4d * current.Bulge);

            var center = new Point2(
                (current.Point.X + next.Point.X) / 2d - dy / chord * offset,
                (current.Point.Y + next.Point.Y) / 2d + dx / chord * offset);

            var radius = center.DistanceTo(current.Point);
            var start = Math.Atan2(
                current.Point.Y - center.Y,
                current.Point.X - center.X);

            yield return new ArcEntity(polyline.Layer, center, radius, start, sweep);
        }
    }
    private static void AddCircle(
        CircleEntity circle,
        Point2 cursor,
        double tolerance,
        SnapModes modes,
        ICollection<SnapResult> candidates)
    {
        if (modes.HasFlag(SnapModes.Center))
        {
            AddCandidate(
                circle.Center,
                SnapKind.Center,
                circle.Layer,
                cursor,
                tolerance,
                candidates);
        }

        if (modes.HasFlag(SnapModes.Nearest))
        {
            var dx = cursor.X - circle.Center.X;
            var dy = cursor.Y - circle.Center.Y;
            var length = Math.Sqrt(dx * dx + dy * dy);

            if (length > Epsilon)
            {
                var point = new Point2(
                    circle.Center.X + dx / length * circle.Radius,
                    circle.Center.Y + dy / length * circle.Radius);

                AddCandidate(
                    point,
                    SnapKind.Nearest,
                    circle.Layer,
                    cursor,
                    tolerance,
                    candidates);
            }
        }
    }

    private static void AddIntersections(
        IReadOnlyList<Segment> segments,
        Point2 cursor,
        double tolerance,
        ICollection<SnapResult> candidates)
    {
        for (var i = 0; i < segments.Count; i++)
        {
            for (var j = i + 1; j < segments.Count; j++)
            {
                var first = segments[i];
                var second = segments[j];

                if (TryIntersect(first, second, out var intersection))
                {
                    AddCandidate(
                        intersection,
                        SnapKind.Intersection,
                        first.Layer,
                        cursor,
                        tolerance,
                        candidates);
                }
            }
        }
    }

    private static bool TryIntersect(
        Segment first,
        Segment second,
        out Point2 intersection)
    {
        intersection = default;

        var p = first.Start;
        var r = Subtract(first.End, first.Start);
        var q = second.Start;
        var s = Subtract(second.End, second.Start);

        var denominator = Cross(r, s);

        if (Math.Abs(denominator) <= Epsilon)
            return false;

        var qMinusP = Subtract(q, p);
        var t = Cross(qMinusP, s) / denominator;
        var u = Cross(qMinusP, r) / denominator;

        if (t < -Epsilon || t > 1 + Epsilon ||
            u < -Epsilon || u > 1 + Epsilon)
        {
            return false;
        }

        intersection = new Point2(
            p.X + t * r.X,
            p.Y + t * r.Y);

        return true;
    }

    private static List<Point2> SampleArc(ArcEntity arc)
    {
        var segmentCount = Math.Clamp(
            (int)Math.Ceiling(Math.Abs(arc.SweepAngle) / (Math.PI / 24d)),
            4,
            256);

        var points = new List<Point2>(segmentCount + 1);

        for (var i = 0; i <= segmentCount; i++)
        {
            var angle = arc.StartAngle +
                        arc.SweepAngle * i / segmentCount;

            points.Add(arc.PointAt(angle));
        }

        return points;
    }

    private static void AddCandidate(
        Point2 point,
        SnapKind kind,
        string layer,
        Point2 cursor,
        double tolerance,
        ICollection<SnapResult> candidates)
    {
        var distance = point.DistanceTo(cursor);

        if (distance <= tolerance)
        {
            candidates.Add(new SnapResult(
                point,
                kind,
                distance,
                layer));
        }
    }

    private static Point2 ClosestPointOnSegment(
        Point2 point,
        Point2 start,
        Point2 end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var lengthSquared = dx * dx + dy * dy;

        if (lengthSquared <= Epsilon)
            return start;

        var t = ((point.X - start.X) * dx +
                 (point.Y - start.Y) * dy) / lengthSquared;

        t = Math.Clamp(t, 0d, 1d);

        return new Point2(
            start.X + t * dx,
            start.Y + t * dy);
    }

    private static Point2 Midpoint(Point2 first, Point2 second)
    {
        return new Point2(
            (first.X + second.X) / 2d,
            (first.Y + second.Y) / 2d);
    }

    private static Point2 Subtract(Point2 first, Point2 second)
    {
        return new Point2(
            first.X - second.X,
            first.Y - second.Y);
    }

    private static double Cross(Point2 first, Point2 second)
    {
        return first.X * second.Y - first.Y * second.X;
    }

    private static int Priority(SnapKind kind)
    {
        return kind switch
        {
            SnapKind.Endpoint => 0,
            SnapKind.Intersection => 1,
            SnapKind.Center => 2,
            SnapKind.Midpoint => 3,
            SnapKind.Nearest => 4,
            _ => 5
        };
    }

    private sealed record Segment(
        Point2 Start,
        Point2 End,
        string Layer);
}