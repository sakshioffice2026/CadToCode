using netDxf;
using netDxf.Entities;
using Vector3 = netDxf.Vector3;
namespace CadToCode.Business.Services;

public struct GeoBounds
{
    public double MinX, MinY, MaxX, MaxY;
    public bool Valid;

    public void Add(double x, double y)
    {
        if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y)) return;

        if (!Valid)
        {
            MinX = MaxX = x;
            MinY = MaxY = y;
            Valid = true;
            return;
        }

        if (x < MinX) MinX = x;
        if (x > MaxX) MaxX = x;
        if (y < MinY) MinY = y;
        if (y > MaxY) MaxY = y;
    }

    public void Add(GeoBounds b)
    {
        if (!b.Valid) return;
        Add(b.MinX, b.MinY);
        Add(b.MaxX, b.MaxY);
    }

    public double DistanceTo(double x, double y)
    {
        var dx = Math.Max(Math.Max(MinX - x, 0), x - MaxX);
        var dy = Math.Max(Math.Max(MinY - y, 0), y - MaxY);
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

public static class ManufacturingGeometry
{
    private static readonly Vector3 WorldZ = Vector3.UnitZ;

    private static bool IsWorldNormal(Vector3 n) =>
        Math.Abs(n.X) < 1e-12 && Math.Abs(n.Y) < 1e-12 && n.Z > 0;

    private static void AddOcs(ref GeoBounds b, double x, double y, double z, Vector3 normal)
    {
        if (IsWorldNormal(normal))
        {
            b.Add(x, y);
            return;
        }

        var w = MathHelper.Transform(new Vector3(x, y, z), normal, CoordinateSystem.Object, CoordinateSystem.World);
        b.Add(w.X, w.Y);
    }

    public static GeoBounds BoxOf(EntityObject e)
    {
        var b = new GeoBounds();

        switch (e)
        {
            case Line l:
                b.Add(l.StartPoint.X, l.StartPoint.Y);
                b.Add(l.EndPoint.X, l.EndPoint.Y);
                break;

            case Circle c:
                AddOcs(ref b, c.Center.X - c.Radius, c.Center.Y - c.Radius, c.Center.Z, c.Normal);
                AddOcs(ref b, c.Center.X + c.Radius, c.Center.Y - c.Radius, c.Center.Z, c.Normal);
                AddOcs(ref b, c.Center.X + c.Radius, c.Center.Y + c.Radius, c.Center.Z, c.Normal);
                AddOcs(ref b, c.Center.X - c.Radius, c.Center.Y + c.Radius, c.Center.Z, c.Normal);
                break;

            case Arc a:
                AddArc(ref b, a);
                break;

            case Ellipse el:
                {
                    var rot = el.Rotation * Math.PI / 180.0;
                    var ra = el.MajorAxis * 0.5;
                    var rb = el.MinorAxis * 0.5;
                    var hx = Math.Sqrt(Math.Pow(ra * Math.Cos(rot), 2) + Math.Pow(rb * Math.Sin(rot), 2));
                    var hy = Math.Sqrt(Math.Pow(ra * Math.Sin(rot), 2) + Math.Pow(rb * Math.Cos(rot), 2));
                    AddOcs(ref b, el.Center.X - hx, el.Center.Y - hy, el.Center.Z, el.Normal);
                    AddOcs(ref b, el.Center.X + hx, el.Center.Y - hy, el.Center.Z, el.Normal);
                    AddOcs(ref b, el.Center.X + hx, el.Center.Y + hy, el.Center.Z, el.Normal);
                    AddOcs(ref b, el.Center.X - hx, el.Center.Y + hy, el.Center.Z, el.Normal);
                    break;
                }

            case Polyline2D p2:
                if (p2.Vertexes.Any(v => Math.Abs(v.Bulge) > 1e-12))
                {
                    foreach (var piece in p2.Explode()) b.Add(BoxOf(piece));
                    break;
                }

                foreach (var v in p2.Vertexes)
                {
                    AddOcs(ref b, v.Position.X, v.Position.Y, p2.Elevation, p2.Normal);
                }

                break;

            case Polyline3D p3:
                foreach (var v in p3.Vertexes) b.Add(v.X, v.Y);
                break;

            case Solid so:
                AddOcs(ref b, so.FirstVertex.X, so.FirstVertex.Y, so.Elevation, so.Normal);
                AddOcs(ref b, so.SecondVertex.X, so.SecondVertex.Y, so.Elevation, so.Normal);
                AddOcs(ref b, so.ThirdVertex.X, so.ThirdVertex.Y, so.Elevation, so.Normal);
                AddOcs(ref b, so.FourthVertex.X, so.FourthVertex.Y, so.Elevation, so.Normal);
                break;

            case Text t:
                AddTextExtent(ref b, t);
                break;

            case MText m:
                AddMTextExtent(ref b, m);
                break;

            case netDxf.Entities.Point pt:
                b.Add(pt.Position.X, pt.Position.Y);
                break;

            case Spline sp:
                foreach (var v in sp.PolygonalVertexes(32)) b.Add(v.X, v.Y);
                break;

            case Hatch h:
                foreach (var path in h.BoundaryPaths)
                {
                    foreach (var edge in path.Edges)
                    {
                        var ent = edge.ConvertTo();
                        if (ent != null) b.Add(BoxOf(ent));
                    }
                }

                break;

            case Leader ld:
                foreach (var v in ld.Vertexes) b.Add(v.X, v.Y);
                break;
        }

        return b;
    }
    private static void AddTextExtent(ref GeoBounds b, Text t)
    {
        var width = (t.Value?.Length ?? 0) * t.Height * (t.WidthFactor > 0 ? t.WidthFactor : 1.0) * 0.6;
        var name = t.Alignment.ToString();
        var shift = name.EndsWith("Right") ? -1.0 : name.EndsWith("Center") ? -0.5 : 0.0;
        var rot = t.Rotation * Math.PI / 180.0;
        var dx = Math.Cos(rot) * width;
        var dy = Math.Sin(rot) * width;

        AddOcs(ref b, t.Position.X + dx * shift, t.Position.Y + dy * shift, t.Position.Z, t.Normal);
        AddOcs(ref b, t.Position.X + dx * (shift + 1.0), t.Position.Y + dy * (shift + 1.0), t.Position.Z, t.Normal);
        AddOcs(ref b, t.Position.X + dx * shift - Math.Sin(rot) * t.Height, t.Position.Y + dy * shift + Math.Cos(rot) * t.Height, t.Position.Z, t.Normal);
    }

    private static void AddMTextExtent(ref GeoBounds b, MText m)
    {
        var lines = (m.Value ?? string.Empty).Split(new[] { "\\P" }, StringSplitOptions.None);
        var longest = 0;

        foreach (var line in lines)
        {
            if (line.Length > longest) longest = line.Length;
        }

        var width = m.RectangleWidth > 0 ? m.RectangleWidth : longest * m.Height * 0.6;
        var height = lines.Length * m.Height * 1.5;
        var name = m.AttachmentPoint.ToString();
        var sx = name.EndsWith("Right") ? -1.0 : name.EndsWith("Center") ? -0.5 : 0.0;
        var sy = name.StartsWith("Top") ? -1.0 : name.StartsWith("Middle") ? -0.5 : 0.0;
        var rot = m.Rotation * Math.PI / 180.0;
        var ux = Math.Cos(rot);
        var uy = Math.Sin(rot);

        foreach (var a in new[] { sx * width, (sx + 1.0) * width })
        {
            foreach (var c in new[] { sy * height, (sy + 1.0) * height })
            {
                b.Add(m.Position.X + a * ux - c * uy, m.Position.Y + a * uy + c * ux);
            }
        }
    }
    private static void AddArc(ref GeoBounds b, Arc a)
    {
        var start = a.StartAngle;
        var end = a.EndAngle;

        while (end <= start) end += 360.0;

        var angles = new List<double> { start, end };
        var first = Math.Ceiling(start / 90.0) * 90.0;

        for (var q = first; q < end; q += 90.0)
        {
            angles.Add(q);
        }

        foreach (var deg in angles)
        {
            var rad = deg * Math.PI / 180.0;
            AddOcs(ref b, a.Center.X + a.Radius * Math.Cos(rad), a.Center.Y + a.Radius * Math.Sin(rad), a.Center.Z, a.Normal);
        }
    }

    public static GeoBounds BoxOfDimension(Dimension d)
    {
        var b = new GeoBounds();

        if (d.Block != null)
        {
            foreach (var e in d.Block.Entities) b.Add(BoxOf(e));
        }

        return b;
    }

    public static bool Inside(GeoBounds b, GeoBounds w) =>
        b.Valid && b.MinX >= w.MinX - 1e-6 && b.MaxX <= w.MaxX + 1e-6 && b.MinY >= w.MinY - 1e-6 && b.MaxY <= w.MaxY + 1e-6;

    public static bool ClipLine(Line l, GeoBounds w, out EntityObject clipped)
    {
        clipped = l;
        double x0 = l.StartPoint.X, y0 = l.StartPoint.Y, x1 = l.EndPoint.X, y1 = l.EndPoint.Y;
        double dx = x1 - x0, dy = y1 - y0, t0 = 0, t1 = 1;

        bool Clip(double p, double q)
        {
            if (Math.Abs(p) < 1e-12) return q >= -1e-6;
            var r = q / p;

            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }

            return true;
        }

        if (!Clip(-dx, x0 - w.MinX) || !Clip(dx, w.MaxX - x0) || !Clip(-dy, y0 - w.MinY) || !Clip(dy, w.MaxY - y0)) return false;
        if (t1 < t0) return false;
        if (l.Clone() is not Line c) return false;

        c.StartPoint = new Vector3(x0 + t0 * dx, y0 + t0 * dy, l.StartPoint.Z);
        c.EndPoint = new Vector3(x0 + t1 * dx, y0 + t1 * dy, l.EndPoint.Z);
        clipped = c;
        return true;
    }
}