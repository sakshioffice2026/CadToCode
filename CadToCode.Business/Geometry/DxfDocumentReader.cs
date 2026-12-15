using System.Text;
using CadToCode.Business.Interfaces;
using CadToCode.Business.Geometry;
using IxMilia.Dxf.Entities;
using IxMilia.Dxf.Blocks;
using IxMilia.Dxf;


namespace CadToCode.Business.Geometry;

public sealed class DxfDocumentReader
{
    private const int MaxEntities = 200_000;
    private const int MaxBlockDepth = 16;
    private const int MaxInsertInstances = 10_000;
    private const int SplineSamples = 64;
    private const double ArcStep = Math.PI / 36.0;

    private readonly IDxfCompatibilityService _compatibility;

    public DxfDocumentReader(IDxfCompatibilityService compatibility)
    {
        _compatibility = compatibility;
    }

    public async Task<CadDocument> ReadAsync(Stream stream, double millimetersPerUnit, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(millimetersPerUnit) || millimetersPerUnit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(millimetersPerUnit));
        }

        using var prepared = await _compatibility.PrepareAsync(stream, cancellationToken);
        if (prepared.IsDwg)
        {
            throw new InvalidOperationException("DWG files cannot be read directly. Export the drawing as DXF.");
        }

        prepared.Stream.Position = 0;

        DxfFile file;
        try
        {
            file = DxfFile.Load(prepared.Stream);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException("The DXF file could not be read.", ex);
        }

        var context = new Context(cancellationToken);

        foreach (var block in file.Blocks)
        {
            if (!string.IsNullOrEmpty(block.Name))
            {
                context.Blocks[block.Name] = block;
            }
        }

        foreach (var layer in file.Layers)
        {
            if (!layer.IsLayerOn)
            {
                context.HiddenLayers.Add(layer.Name);
            }
        }

        var scale = new Transform(millimetersPerUnit, 0, 0, millimetersPerUnit, 0, 0);
        Process(file.Entities.Where(e => !e.IsInPaperSpace), scale, context, 0, null);

        var document = context.Document;
        document.Tolerance = MeasureTolerance(document);

        if (context.Approximated)
        {
            document.Warnings.Add("Curves were approximated with straight segments.");
        }

        if (context.Truncated)
        {
            document.Warnings.Add("The drawing is too large. Only part of it was read.");
        }

        if (document.Skipped.Count > 0)
        {
            var summary = string.Join(", ", document.Skipped.Select(p => $"{p.Key} x{p.Value}"));
            document.Warnings.Add("Unsupported entities were skipped: " + summary + ".");
        }

        return document;
    }

    private static void Process(IEnumerable<DxfEntity> entities, Transform transform, Context context, int depth, string? insertLayer)
    {
        foreach (var entity in entities)
        {
            context.Token.ThrowIfCancellationRequested();

            if (context.Truncated)
            {
                return;
            }

            var layer = entity.Layer == "0" && insertLayer is not null ? insertLayer : entity.Layer;

            if (!entity.IsVisible || context.HiddenLayers.Contains(layer))
            {
                continue;
            }

            switch (entity)
            {
                case DxfLine line:
                    context.Add(new LineEntity(layer,
                        transform.Apply(line.P1.X, line.P1.Y),
                        transform.Apply(line.P2.X, line.P2.Y)));
                    break;

                case DxfArc arc:
                    var sweep = (arc.EndAngle - arc.StartAngle) % 360.0;
                    if (sweep <= 0)
                    {
                        sweep += 360.0;
                    }

                    AddArc(context, transform.WithNormal(arc.Normal), layer,
                        new Point2(arc.Center.X, arc.Center.Y), arc.Radius,
                        arc.StartAngle * Math.PI / 180.0, sweep * Math.PI / 180.0);
                    break;

                case DxfCircle circle:
                    AddCircle(context, transform.WithNormal(circle.Normal), layer,
                        new Point2(circle.Center.X, circle.Center.Y), circle.Radius);
                    break;

                case DxfLwPolyline light:
                    AddPolyline(context, transform.WithNormal(light.ExtrusionDirection), layer,
                        light.Vertices.Select(v => new PolyVertex(new Point2(v.X, v.Y), v.Bulge)).ToList(),
                        light.IsClosed);
                    break;

                case DxfPolyline polyline when !polyline.IsPolyfaceMesh && !polyline.Is3DPolygonMesh:
                    AddPolyline(context, transform, layer,
                        polyline.Vertices
                            .Select(v => new PolyVertex(new Point2(v.Location.X, v.Location.Y), v.Bulge))
                            .ToList(),
                        polyline.IsClosed);
                    break;

                case DxfEllipse ellipse:
                    AddEllipse(context, transform, layer, ellipse);
                    break;

                case DxfSpline spline:
                    AddSpline(context, transform, layer, spline);
                    break;

                case DxfText text:
                    AddText(context, transform, layer, text.Value, text.Location.X, text.Location.Y, text.TextHeight);
                    break;

                case DxfMText mText:
                    var builder = new StringBuilder();
                    foreach (var chunk in mText.ExtendedText)
                    {
                        builder.Append(chunk);
                    }

                    builder.Append(mText.Text);
                    AddText(context, transform, layer, builder.ToString(),
                        mText.InsertionPoint.X, mText.InsertionPoint.Y, mText.InitialTextHeight);
                    break;

                case DxfInsert insert:
                    ProcessInsert(insert, layer, transform, context, depth);
                    break;

                case DxfDimensionBase:
                case DxfHatch:
                case DxfSeqend:
                case DxfVertex:
                case DxfAttribute:
                case DxfAttributeDefinition:
                    context.Document.Skip(entity.EntityTypeString);
                    break;

                default:
                    context.Document.Skip(entity.EntityTypeString);
                    break;
            }
        }
    }

    private static void ProcessInsert(DxfInsert insert, string layer, Transform parent, Context context, int depth)
    {
        var name = insert.Name;
        var columns = Math.Max((int)insert.ColumnCount, 1);
        var rows = Math.Max((int)insert.RowCount, 1);

        if (string.IsNullOrEmpty(name)
            || !context.Blocks.TryGetValue(name, out var block)
            || depth >= MaxBlockDepth
            || (long)columns * rows > MaxInsertInstances
            || !context.BlockStack.Add(name))
        {
            context.Document.Skip("INSERT");
            return;
        }

        var outer = parent.WithNormal(insert.ExtrusionDirection);
        var angle = insert.Rotation * Math.PI / 180.0;
        var cos = Math.Cos(angle);
        var sin = Math.Sin(angle);

        for (var row = 0; row < rows && !context.Truncated; row++)
        {
            for (var column = 0; column < columns && !context.Truncated; column++)
            {
                var offsetX = column * insert.ColumnSpacing;
                var offsetY = row * insert.RowSpacing;
                var a = cos * insert.XScaleFactor;
                var b = sin * insert.XScaleFactor;
                var c = -sin * insert.YScaleFactor;
                var d = cos * insert.YScaleFactor;
                var tx = insert.Location.X + cos * offsetX - sin * offsetY - (a * block.BasePoint.X + c * block.BasePoint.Y);
                var ty = insert.Location.Y + sin * offsetX + cos * offsetY - (b * block.BasePoint.X + d * block.BasePoint.Y);

                Process(block.Entities, new Transform(a, b, c, d, tx, ty).Then(outer), context, depth + 1, layer);
            }
        }

        context.BlockStack.Remove(name);
    }

    private static void AddArc(Context context, Transform transform, string layer, Point2 center, double radius, double start, double sweep)
    {
        if (radius <= 0)
        {
            return;
        }

        if (!transform.IsSimilarity(out var scale))
        {
            context.Approximated = true;
            context.Add(new PolylineEntity(layer, Sample(transform, center, radius, start, sweep), false));
            return;
        }

        var newCenter = transform.Apply(center.X, center.Y);
        var from = transform.IsMirrored ? start + sweep : start;
        var first = transform.Apply(center.X + radius * Math.Cos(from), center.Y + radius * Math.Sin(from));
        var newStart = Math.Atan2(first.Y - newCenter.Y, first.X - newCenter.X);

        context.Add(new ArcEntity(layer, newCenter, radius * scale, newStart, sweep));
    }

    private static void AddCircle(Context context, Transform transform, string layer, Point2 center, double radius)
    {
        if (radius <= 0)
        {
            return;
        }

        if (transform.IsSimilarity(out var scale))
        {
            context.Add(new CircleEntity(layer, transform.Apply(center.X, center.Y), radius * scale));
            return;
        }

        context.Approximated = true;
        var points = Sample(transform, center, radius, 0, 2 * Math.PI);
        points.RemoveAt(points.Count - 1);
        context.Add(new PolylineEntity(layer, points, true));
    }

    private static List<PolyVertex> Sample(Transform transform, Point2 center, double radius, double start, double sweep)
    {
        var steps = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / ArcStep));
        var points = new List<PolyVertex>(steps + 1);

        for (var i = 0; i <= steps; i++)
        {
            var angle = start + sweep * i / steps;
            points.Add(new PolyVertex(
                transform.Apply(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle)), 0));
        }

        return points;
    }

    private static void AddPolyline(Context context, Transform transform, string layer, List<PolyVertex> vertices, bool closed)
    {
        if (vertices.Count < 2)
        {
            return;
        }

        if (transform.IsSimilarity(out _))
        {
            var sign = transform.IsMirrored ? -1.0 : 1.0;
            var mapped = vertices
                .Select(v => new PolyVertex(transform.Apply(v.Point.X, v.Point.Y), v.Bulge * sign))
                .ToList();
            context.Add(new PolylineEntity(layer, mapped, closed));
            return;
        }

        var flat = new List<PolyVertex>();
        for (var i = 0; i < vertices.Count; i++)
        {
            var current = vertices[i];
            flat.Add(new PolyVertex(transform.Apply(current.Point.X, current.Point.Y), 0));

            if (Math.Abs(current.Bulge) < 1e-9 || (!closed && i == vertices.Count - 1))
            {
                continue;
            }

            var next = vertices[(i + 1) % vertices.Count].Point;
            var dx = next.X - current.Point.X;
            var dy = next.Y - current.Point.Y;
            var chord = Math.Sqrt(dx * dx + dy * dy);
            if (chord < 1e-12)
            {
                continue;
            }

            context.Approximated = true;
            var offset = chord * (1 - current.Bulge * current.Bulge) / (4 * current.Bulge);
            var center = new Point2(
                (current.Point.X + next.X) / 2 - dy / chord * offset,
                (current.Point.Y + next.Y) / 2 + dx / chord * offset);
            var radius = center.DistanceTo(current.Point);
            var start = Math.Atan2(current.Point.Y - center.Y, current.Point.X - center.X);
            var arc = Sample(transform, center, radius, start, 4 * Math.Atan(current.Bulge));
            flat.AddRange(arc.Skip(1).Take(arc.Count - 2));
        }

        context.Add(new PolylineEntity(layer, flat, closed));
    }

    private static void AddEllipse(Context context, Transform transform, string layer, DxfEllipse ellipse)
    {
        var majorX = ellipse.MajorAxis.X;
        var majorY = ellipse.MajorAxis.Y;
        var direction = ellipse.Normal.Z < 0 ? -1.0 : 1.0;
        var minorX = -majorY * ellipse.MinorAxisRatio * direction;
        var minorY = majorX * ellipse.MinorAxisRatio * direction;

        var start = ellipse.StartParameter;
        var end = ellipse.EndParameter;
        while (end <= start)
        {
            end += 2 * Math.PI;
        }

        var closed = end - start >= 2 * Math.PI - 1e-6;
        var steps = Math.Max(8, (int)Math.Ceiling((end - start) / ArcStep));
        var points = new List<PolyVertex>(steps + 1);

        for (var i = 0; i <= (closed ? steps - 1 : steps); i++)
        {
            var t = start + (end - start) * i / steps;
            points.Add(new PolyVertex(transform.Apply(
                ellipse.Center.X + majorX * Math.Cos(t) + minorX * Math.Sin(t),
                ellipse.Center.Y + majorY * Math.Cos(t) + minorY * Math.Sin(t)), 0));
        }

        context.Approximated = true;
        context.Add(new PolylineEntity(layer, points, closed));
    }

    private static void AddSpline(Context context, Transform transform, string layer, DxfSpline spline)
    {
        var points = spline.FitPoints.Count >= 2
            ? spline.FitPoints.Select(p => (p.X, p.Y)).ToList()
            : EvaluateSpline(spline);

        if (points.Count < 2)
        {
            context.Document.Skip("SPLINE");
            return;
        }

        var mapped = points.Select(p => new PolyVertex(transform.Apply(p.Item1, p.Item2), 0)).ToList();
        context.Approximated = true;
        context.Add(new PolylineEntity(layer, mapped, false));
    }

    private static List<(double, double)> EvaluateSpline(DxfSpline spline)
    {
        var control = spline.ControlPoints.Select(p => (p.Point.X, p.Point.Y)).ToList();
        var knots = spline.KnotValues;
        var degree = spline.DegreeOfCurve;
        var count = control.Count;

        if (degree < 1 || count <= degree || knots.Count != count + degree + 1 || knots[count] <= knots[degree])
        {
            return control;
        }

        var result = new List<(double, double)>(SplineSamples + 1);

        for (var i = 0; i <= SplineSamples; i++)
        {
            var t = knots[degree] + (knots[count] - knots[degree]) * i / SplineSamples;
            var span = degree;
            while (span < count - 1 && t >= knots[span + 1])
            {
                span++;
            }

            var work = new (double X, double Y)[degree + 1];
            for (var j = 0; j <= degree; j++)
            {
                work[j] = control[j + span - degree];
            }

            for (var r = 1; r <= degree; r++)
            {
                for (var j = degree; j >= r; j--)
                {
                    var left = knots[j + span - degree];
                    var denominator = knots[j + 1 + span - r] - left;
                    var alpha = denominator == 0 ? 0 : (t - left) / denominator;
                    work[j] = (
                        (1 - alpha) * work[j - 1].X + alpha * work[j].X,
                        (1 - alpha) * work[j - 1].Y + alpha * work[j].Y);
                }
            }

            result.Add((work[degree].X, work[degree].Y));
        }

        return result;
    }

    private static void AddText(Context context, Transform transform, string layer, string? value, double x, double y, double height)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        transform.IsSimilarity(out var scale);
        context.Add(new TextEntity(layer, transform.Apply(x, y), value.Trim(), height * scale));
    }

    private static TolerancePolicy MeasureTolerance(CadDocument document)
    {
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;

        void Include(Point2 point, double radius = 0)
        {
            minX = Math.Min(minX, point.X - radius);
            minY = Math.Min(minY, point.Y - radius);
            maxX = Math.Max(maxX, point.X + radius);
            maxY = Math.Max(maxY, point.Y + radius);
        }

        foreach (var entity in document.Entities)
        {
            switch (entity)
            {
                case LineEntity line:
                    Include(line.Start);
                    Include(line.End);
                    break;
                case ArcEntity arc:
                    Include(arc.Center, arc.Radius);
                    break;
                case CircleEntity circle:
                    Include(circle.Center, circle.Radius);
                    break;
                case PolylineEntity polyline:
                    foreach (var vertex in polyline.Vertices)
                    {
                        Include(vertex.Point);
                    }

                    break;
            }
        }

        return maxX >= minX
            ? TolerancePolicy.FromExtents(maxX - minX, maxY - minY)
            : TolerancePolicy.FromExtents(0, 0);
    }

    private sealed class Context
    {
        public Context(CancellationToken token)
        {
            Token = token;
        }

        public CancellationToken Token { get; }
        public CadDocument Document { get; } = new();
        public Dictionary<string, DxfBlock> Blocks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> BlockStack { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> HiddenLayers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Approximated { get; set; }
        public bool Truncated { get; private set; }

        public void Add(CadEntity entity)
        {
            if (Document.Entities.Count >= MaxEntities)
            {
                Truncated = true;
                return;
            }

            Document.Add(entity);
        }
    }

    private readonly record struct Transform(double A, double B, double C, double D, double Tx, double Ty)
    {
        public bool IsMirrored => A * D - B * C < 0;

        public Point2 Apply(double x, double y) => new(A * x + C * y + Tx, B * x + D * y + Ty);

        public Transform Then(Transform outer) => new(
            outer.A * A + outer.C * B,
            outer.B * A + outer.D * B,
            outer.A * C + outer.C * D,
            outer.B * C + outer.D * D,
            outer.A * Tx + outer.C * Ty + outer.Tx,
            outer.B * Tx + outer.D * Ty + outer.Ty);

        public Transform WithNormal(DxfVector normal) =>
            normal.Z < 0 ? new Transform(-1, 0, 0, 1, 0, 0).Then(this) : this;

        public bool IsSimilarity(out double scale)
        {
            var first = Math.Sqrt(A * A + B * B);
            var second = Math.Sqrt(C * C + D * D);
            var dot = A * C + B * D;
            var limit = 1e-9 * Math.Max(1, first * second);

            scale = (first + second) / 2;
            return Math.Abs(first - second) <= 1e-9 * Math.Max(1, first) && Math.Abs(dot) <= limit;
        }
    }
}
