using System.Globalization;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using CadToCode.Business.Geometry;
using CadToCode.Database.Enums;
using CadToCode.Models.Constants;
using CadToCode.Models.Enums;
using SkiaSharp;

namespace CadToCode.Business.Conversion;

/// <summary>
/// Exports a DXF or DWG drawing as PDF, SVG, PNG or an entities table (CSV). A DWG is first written as DXF
/// by the external converter. Output is vector except PNG, and is always drawn from geometry in millimetres.
/// </summary>
public sealed class CadExportConverter : IFormatConverter
{
    public const string PngWidthKey = "png-width-px";

    private const double MarginMm = 10.0;
    private const double MmToPoints = 72.0 / 25.4;
    private const double MaxUnsizedPageMm = 5000.0;
    private const double CoordinateLimit = 1e9;
    private const double LineWidthMm = 0.25;
    private const double SagittaMm = 0.01;
    private const int DefaultPngWidth = 2000;
    private const int MinPngWidth = 200;
    private const int MaxPngWidth = 8000;
    private const int MaxPngHeight = 16000;

    private readonly ICadSourceReader _reader;
    private readonly IDwgEngine _engine;

    public CadExportConverter(ICadSourceReader reader, IDwgEngine engine)
    {
        _reader = reader;
        _engine = engine;
    }

    public string Key => "cad-export";

    public bool CanConvert(FileKind source, TargetFormat target) =>
        (source == FileKind.Dxf || source == FileKind.Dwg)
        && target is TargetFormat.Pdf or TargetFormat.Svg or TargetFormat.Png or TargetFormat.EntitiesCsv;

    public string? Validate(ConversionContext context)
    {
        if (!CanConvert(context.File.Kind, context.Target))
        {
            return "This converter exports DXF and DWG drawings only.";
        }

        if (context.File.Kind == FileKind.Dwg && !_engine.IsConfigured)
        {
            return "DWG is a closed format and no DWG converter is configured. Ask an administrator to set ConverterOptions:DwgConverterPath, or export the drawing as DXF.";
        }

        if (context.Target == TargetFormat.Pdf && TryGetParameter(context, OperationParameterKeys.Sheet, out var sheet)
            && !TryParseSheet(sheet, out _, out _, out _))
        {
            return "Sheet size must be A3, A2 or A1.";
        }

        if (context.Target == TargetFormat.Png && TryGetParameter(context, PngWidthKey, out var width)
            && (!int.TryParse(width, NumberStyles.None, CultureInfo.InvariantCulture, out var pixels)
                || pixels < MinPngWidth || pixels > MaxPngWidth))
        {
            return $"PNG width must be a whole number from {MinPngWidth} to {MaxPngWidth} pixels.";
        }

        return null;
    }

    public async Task<ConversionOutput> ConvertAsync(ConversionContext context, CancellationToken cancellationToken = default)
    {
        var invalid = Validate(context);
        if (invalid is not null)
        {
            return ConversionOutput.Failed(invalid);
        }

        var source = await _reader.ReadAsync(context, cancellationToken);
        if (!source.Success || source.Document is null)
        {
            return ConversionOutput.Failed(source.ErrorMessage ?? "The drawing could not be read.");
        }

        var document = source.Document;
        var warnings = new List<string>(source.Warnings);

        try
        {
            return await Task.Run(() => Export(context, document, warnings, cancellationToken), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ConversionOutput.Failed($"The drawing could not be exported as {context.Target.Label()}.");
        }
    }

    private static ConversionOutput Export(
        ConversionContext context,
        CadDocument document,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        byte[] bytes;

        if (context.Target == TargetFormat.EntitiesCsv)
        {
            bytes = WriteCsv(document, cancellationToken);
            warnings.Add("Coordinates and lengths are in millimetres.");
        }
        else
        {
            var scene = BuildScene(document, warnings, cancellationToken);
            if (scene.Strokes.Count == 0 && scene.Labels.Count == 0)
            {
                return ConversionOutput.Failed("The drawing has no entities that can be drawn.");
            }

            switch (context.Target)
            {
                case TargetFormat.Pdf:
                {
                    string? sheetName = null;
                    double sheetWidth = 0, sheetHeight = 0;
                    if (TryGetParameter(context, OperationParameterKeys.Sheet, out var sheet)
                        && TryParseSheet(sheet, out sheetName, out sheetWidth, out sheetHeight))
                    {
                        // Sheet size is set below.
                    }

                    if (sheetName is null
                        && (scene.Width + 2 * MarginMm > MaxUnsizedPageMm || scene.Height + 2 * MarginMm > MaxUnsizedPageMm))
                    {
                        return ConversionOutput.Failed(
                            $"The drawing is larger than {MaxUnsizedPageMm:0} mm and cannot be a 1:1 PDF page. Choose a sheet size (A3, A2 or A1).");
                    }

                    var layout = PlaceOnPage(scene, sheetName, sheetWidth, sheetHeight);
                    bytes = WritePdf(scene, layout, context.File.OriginalFileName, cancellationToken);
                    warnings.Add(DescribeScale(layout));
                    break;
                }

                case TargetFormat.Svg:
                {
                    var layout = PlaceOnPage(scene, null, 0, 0);
                    bytes = Encoding.UTF8.GetBytes(WriteSvg(scene, layout, cancellationToken));
                    warnings.Add(DescribeScale(layout));
                    break;
                }

                case TargetFormat.Png:
                {
                    var pixelWidth = DefaultPngWidth;
                    if (TryGetParameter(context, PngWidthKey, out var widthText))
                    {
                        pixelWidth = int.Parse(widthText, NumberStyles.None, CultureInfo.InvariantCulture);
                    }

                    var layout = PlaceOnPage(scene, null, 0, 0);
                    var pixelsPerMm = pixelWidth / layout.PageWidth;
                    var pixelHeight = (int)Math.Ceiling(layout.PageHeight * pixelsPerMm);
                    if (pixelHeight > MaxPngHeight)
                    {
                        return ConversionOutput.Failed(
                            $"The drawing is too tall for a PNG at this width. Use a smaller width or export as PDF or SVG.");
                    }

                    bytes = WritePng(scene, layout, pixelWidth, Math.Max(1, pixelHeight), pixelsPerMm, cancellationToken);
                    warnings.Add(
                        $"Raster image, {1.0 / pixelsPerMm:0.####} mm per pixel. Do not take measurements from it; use the PDF, SVG or DXF.");
                    break;
                }

                default:
                    return ConversionOutput.Failed("The target format is not supported.");
            }
        }

        if (bytes.Length == 0)
        {
            return ConversionOutput.Failed($"The drawing could not be exported as {context.Target.Label()}.");
        }

        return new ConversionOutput
        {
            Success = true,
            OutputFileName = SafeBaseName(context.File.OriginalFileName) + context.Target.Extension(),
            OutputBytes = bytes,
            IsVerified = context.File.TrustLevel == TrustLevel.Verified,
            Warnings = warnings
        };
    }

    // ---------------------------------------------------------------- scene

    private sealed record Stroke(string Layer, Point2[] Points, bool Closed);

    private sealed record Label(string Layer, Point2 Position, string Text, double Height);

    private sealed class Scene
    {
        public List<Stroke> Strokes { get; } = new();

        public List<Label> Labels { get; } = new();

        public double MinX { get; private set; } = double.MaxValue;

        public double MinY { get; private set; } = double.MaxValue;

        public double MaxX { get; private set; } = double.MinValue;

        public double MaxY { get; private set; } = double.MinValue;

        public double Width => Math.Max(MaxX - MinX, 1.0);

        public double Height => Math.Max(MaxY - MinY, 1.0);

        public void Extend(double x, double y)
        {
            MinX = Math.Min(MinX, x);
            MinY = Math.Min(MinY, y);
            MaxX = Math.Max(MaxX, x);
            MaxY = Math.Max(MaxY, y);
        }

        public void AddStroke(string layer, Point2[] points, bool closed)
        {
            foreach (var p in points)
            {
                Extend(p.X, p.Y);
            }

            Strokes.Add(new Stroke(layer, points, closed));
        }

        public void AddLabel(Label label)
        {
            Extend(label.Position.X, label.Position.Y);
            Extend(label.Position.X + label.Text.Length * 0.6 * label.Height, label.Position.Y + label.Height);
            Labels.Add(label);
        }
    }

    private static Scene BuildScene(CadDocument document, List<string> warnings, CancellationToken cancellationToken)
    {
        var scene = new Scene();
        var unusable = 0;
        var unsizedText = 0;
        var counter = 0;

        foreach (var entity in document.Entities)
        {
            if ((++counter & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            switch (entity)
            {
                case LineEntity line when IsUsable(line.Start) && IsUsable(line.End):
                    scene.AddStroke(line.Layer, new[] { line.Start, line.End }, false);
                    break;

                case ArcEntity arc when IsUsable(arc.Center) && IsFiniteSmall(arc.Radius) && arc.Radius > 0
                                        && double.IsFinite(arc.StartAngle) && double.IsFinite(arc.SweepAngle):
                    scene.AddStroke(arc.Layer, SampleArc(arc.Center, arc.Radius, arc.StartAngle, arc.SweepAngle).ToArray(), false);
                    break;

                case CircleEntity circle when IsUsable(circle.Center) && IsFiniteSmall(circle.Radius) && circle.Radius > 0:
                {
                    var points = SampleArc(circle.Center, circle.Radius, 0, 2 * Math.PI);
                    points.RemoveAt(points.Count - 1);
                    scene.AddStroke(circle.Layer, points.ToArray(), true);
                    break;
                }

                case PolylineEntity poly when poly.Vertices.Count >= 2
                                              && poly.Vertices.All(v => IsUsable(v.Point) && double.IsFinite(v.Bulge)):
                    scene.AddStroke(poly.Layer, SamplePolyline(poly).ToArray(), poly.IsClosed);
                    break;

                case TextEntity text when IsUsable(text.Position):
                {
                    if (!double.IsFinite(text.Height) || text.Height <= 0 || text.Height > 100000 || string.IsNullOrWhiteSpace(text.Value))
                    {
                        unsizedText++;
                        break;
                    }

                    scene.AddLabel(new Label(text.Layer, text.Position, StripControl(text.Value), text.Height));
                    break;
                }

                default:
                    unusable++;
                    break;
            }
        }

        if (unusable > 0)
        {
            warnings.Add($"{unusable} entities had unusable coordinates and were left out.");
        }

        if (unsizedText > 0)
        {
            warnings.Add($"{unsizedText} text entities had no usable height and were left out.");
        }

        return scene;
    }

    private static bool IsUsable(Point2 p) =>
        double.IsFinite(p.X) && double.IsFinite(p.Y) && Math.Abs(p.X) < CoordinateLimit && Math.Abs(p.Y) < CoordinateLimit;

    private static bool IsFiniteSmall(double value) => double.IsFinite(value) && Math.Abs(value) < CoordinateLimit;

    private static double StepFor(double radius)
    {
        var step = 2.0 * Math.Acos(Math.Clamp(1.0 - SagittaMm / radius, -1.0, 1.0));
        return Math.Clamp(step, 0.5 * Math.PI / 180.0, 10.0 * Math.PI / 180.0);
    }

    private static List<Point2> SampleArc(Point2 center, double radius, double startAngle, double sweep)
    {
        var count = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / StepFor(radius)));
        var points = new List<Point2>(count + 1);

        for (var i = 0; i <= count; i++)
        {
            var angle = startAngle + sweep * i / count;
            points.Add(new Point2(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle)));
        }

        return points;
    }

    private static List<Point2> SamplePolyline(PolylineEntity poly)
    {
        var vertices = poly.Vertices;
        var count = vertices.Count;
        var segments = poly.IsClosed ? count : count - 1;
        var points = new List<Point2>(count) { vertices[0].Point };

        for (var i = 0; i < segments; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % count];
            var lastClosing = poly.IsClosed && i == segments - 1;

            if (a.Bulge != 0 && TryBulgeArc(a.Point, b.Point, a.Bulge, out var center, out var radius, out var start, out var sweep))
            {
                var arc = SampleArc(center, radius, start, sweep);
                for (var k = 1; k < arc.Count - 1; k++)
                {
                    points.Add(arc[k]);
                }
            }

            if (!lastClosing)
            {
                points.Add(b.Point);
            }
        }

        return points;
    }

    private static bool TryBulgeArc(
        Point2 a, Point2 b, double bulge, out Point2 center, out double radius, out double startAngle, out double sweep)
    {
        center = default;
        radius = 0;
        startAngle = 0;
        sweep = 4.0 * Math.Atan(bulge);

        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var chord = Math.Sqrt(dx * dx + dy * dy);
        var half = sweep / 2.0;

        if (chord < 1e-12 || Math.Abs(Math.Sin(half)) < 1e-12 || Math.Abs(Math.Tan(half)) < 1e-12)
        {
            return false;
        }

        radius = Math.Abs(chord / (2.0 * Math.Sin(half)));
        var offset = (chord / 2.0) / Math.Tan(half);
        var midX = (a.X + b.X) / 2.0;
        var midY = (a.Y + b.Y) / 2.0;
        center = new Point2(midX + (-dy / chord) * offset, midY + (dx / chord) * offset);
        startAngle = Math.Atan2(a.Y - center.Y, a.X - center.X);

        return IsUsable(center) && IsFiniteSmall(radius);
    }

    // ---------------------------------------------------------------- page layout

    private readonly record struct Layout(
        double PageWidth, double PageHeight, double Scale, double OffsetX, double OffsetY, string? Sheet);

    private static Layout PlaceOnPage(Scene scene, string? sheetName, double sheetWidth, double sheetHeight)
    {
        if (sheetName is null)
        {
            return new Layout(scene.Width + 2 * MarginMm, scene.Height + 2 * MarginMm, 1.0, MarginMm, MarginMm, null);
        }

        var pageWidth = sheetWidth;
        var pageHeight = sheetHeight;
        if (scene.Height > scene.Width)
        {
            (pageWidth, pageHeight) = (pageHeight, pageWidth);
        }

        // Never enlarge: a small drawing stays 1:1 and is centred.
        var scale = Math.Min(1.0, Math.Min((pageWidth - 2 * MarginMm) / scene.Width, (pageHeight - 2 * MarginMm) / scene.Height));
        var offsetX = (pageWidth - scene.Width * scale) / 2.0;
        var offsetY = (pageHeight - scene.Height * scale) / 2.0;

        return new Layout(pageWidth, pageHeight, scale, offsetX, offsetY, sheetName);
    }

    private static string DescribeScale(Layout layout) =>
        layout.Scale >= 0.9999
            ? "Drawn 1:1: 1 mm in the drawing is 1 mm on the page."
            : $"Drawn at 1:{1.0 / layout.Scale:0.##} on {layout.Sheet}. Dimensions on the page are reduced by that factor.";

    private static double MapX(Scene scene, Layout layout, double x) =>
        layout.OffsetX + (x - scene.MinX) * layout.Scale;

    private static double MapY(Scene scene, Layout layout, double y) =>
        layout.PageHeight - (layout.OffsetY + (y - scene.MinY) * layout.Scale);

    // ---------------------------------------------------------------- writers

    private static byte[] WritePdf(Scene scene, Layout layout, string? fileName, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();

        var metadata = new SKDocumentPdfMetadata
        {
            Title = SafeBaseName(fileName),
            Creator = "Linework",
            Producer = "Linework"
        };

        using (var pdf = SKDocument.CreatePdf(buffer, metadata))
        {
            var canvas = pdf.BeginPage((float)(layout.PageWidth * MmToPoints), (float)(layout.PageHeight * MmToPoints));
            canvas.Scale((float)MmToPoints);
            Draw(canvas, scene, layout, LineWidthMm, cancellationToken);
            pdf.EndPage();
            pdf.Close();
        }

        return buffer.ToArray();
    }

    private static byte[] WritePng(
        Scene scene, Layout layout, int width, int height, double pixelsPerMm, CancellationToken cancellationToken)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);
        canvas.Scale((float)pixelsPerMm);

        Draw(canvas, scene, layout, Math.Max(LineWidthMm, 1.2 / pixelsPerMm), cancellationToken);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void Draw(SKCanvas canvas, Scene scene, Layout layout, double strokeMm, CancellationToken cancellationToken)
    {
        using var linePaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)strokeMm,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            Color = SKColors.Black
        };

        using var textPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = SKColors.Black
        };

        var counter = 0;
        foreach (var stroke in scene.Strokes)
        {
            if ((++counter & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            using var path = new SKPath();
            for (var i = 0; i < stroke.Points.Length; i++)
            {
                var x = (float)MapX(scene, layout, stroke.Points[i].X);
                var y = (float)MapY(scene, layout, stroke.Points[i].Y);

                if (i == 0)
                {
                    path.MoveTo(x, y);
                }
                else
                {
                    path.LineTo(x, y);
                }
            }

            if (stroke.Closed)
            {
                path.Close();
            }

            canvas.DrawPath(path, linePaint);
        }

        foreach (var label in scene.Labels)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var font = new SKFont(SKTypeface.Default, (float)(label.Height * layout.Scale));
            canvas.DrawText(
                label.Text,
                (float)MapX(scene, layout, label.Position.X),
                (float)MapY(scene, layout, label.Position.Y),
                font,
                textPaint);
        }
    }

    private static string WriteSvg(Scene scene, Layout layout, CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(F(layout.PageWidth)).Append("mm\" height=\"")
            .Append(F(layout.PageHeight)).Append("mm\" viewBox=\"0 0 ").Append(F(layout.PageWidth)).Append(' ')
            .Append(F(layout.PageHeight)).Append("\">\n");
        sb.Append("<rect width=\"").Append(F(layout.PageWidth)).Append("\" height=\"").Append(F(layout.PageHeight))
            .Append("\" fill=\"#ffffff\"/>\n");

        var layers = scene.Strokes.Select(s => s.Layer)
            .Concat(scene.Labels.Select(l => l.Layer))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(l => l, StringComparer.OrdinalIgnoreCase);

        foreach (var layer in layers)
        {
            cancellationToken.ThrowIfCancellationRequested();

            sb.Append("<g data-layer=\"").Append(Xml(layer)).Append("\" fill=\"none\" stroke=\"#000000\" stroke-width=\"")
                .Append(F(LineWidthMm)).Append("\" stroke-linecap=\"round\" stroke-linejoin=\"round\">\n");

            foreach (var stroke in scene.Strokes.Where(s => string.Equals(s.Layer, layer, StringComparison.OrdinalIgnoreCase)))
            {
                sb.Append("<path d=\"");
                for (var i = 0; i < stroke.Points.Length; i++)
                {
                    sb.Append(i == 0 ? 'M' : 'L')
                        .Append(F(MapX(scene, layout, stroke.Points[i].X))).Append(' ')
                        .Append(F(MapY(scene, layout, stroke.Points[i].Y)));
                }

                sb.Append(stroke.Closed ? "Z\"/>\n" : "\"/>\n");
            }

            foreach (var label in scene.Labels.Where(l => string.Equals(l.Layer, layer, StringComparison.OrdinalIgnoreCase)))
            {
                sb.Append("<text x=\"").Append(F(MapX(scene, layout, label.Position.X))).Append("\" y=\"")
                    .Append(F(MapY(scene, layout, label.Position.Y))).Append("\" font-size=\"")
                    .Append(F(label.Height * layout.Scale)).Append("\" font-family=\"sans-serif\" fill=\"#000000\" stroke=\"none\">")
                    .Append(Xml(label.Text)).Append("</text>\n");
            }

            sb.Append("</g>\n");
        }

        sb.Append("</svg>\n");
        return sb.ToString();
    }

    private static byte[] WriteCsv(CadDocument document, CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        sb.Append("Index,Type,Layer,X1_mm,Y1_mm,X2_mm,Y2_mm,CenterX_mm,CenterY_mm,Radius_mm,StartAngle_deg,SweepAngle_deg,Closed,VertexCount,Length_mm,Height_mm,Text\r\n");

        var index = 0;
        foreach (var entity in document.Entities)
        {
            if ((index & 1023) == 1023)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            index++;
            string[] cells;

            switch (entity)
            {
                case LineEntity line:
                    cells = Row(index, "Line", line.Layer, line.Start.X, line.Start.Y, line.End.X, line.End.Y,
                        null, null, null, null, null, null, null, line.Start.DistanceTo(line.End), null, null);
                    break;

                case ArcEntity arc:
                    cells = Row(index, "Arc", arc.Layer, arc.Start.X, arc.Start.Y, arc.End.X, arc.End.Y,
                        arc.Center.X, arc.Center.Y, arc.Radius, arc.StartAngle * 180.0 / Math.PI, arc.SweepAngle * 180.0 / Math.PI,
                        null, null, arc.Radius * Math.Abs(arc.SweepAngle), null, null);
                    break;

                case CircleEntity circle:
                    cells = Row(index, "Circle", circle.Layer, null, null, null, null,
                        circle.Center.X, circle.Center.Y, circle.Radius, null, null,
                        null, null, 2.0 * Math.PI * circle.Radius, null, null);
                    break;

                case PolylineEntity poly:
                {
                    var first = poly.Vertices.Count > 0 ? poly.Vertices[0].Point : default;
                    var last = poly.Vertices.Count > 0 ? poly.Vertices[^1].Point : default;
                    cells = Row(index, "Polyline", poly.Layer, first.X, first.Y, last.X, last.Y,
                        null, null, null, null, null, poly.IsClosed ? "true" : "false", poly.Vertices.Count,
                        PolylineLength(poly), null, null);
                    break;
                }

                case TextEntity text:
                    cells = Row(index, "Text", text.Layer, text.Position.X, text.Position.Y, null, null,
                        null, null, null, null, null, null, null, null, text.Height, text.Value);
                    break;

                default:
                    cells = Row(index, entity.GetType().Name.Replace("Entity", string.Empty), entity.Layer,
                        null, null, null, null, null, null, null, null, null, null, null, null, null, null);
                    break;
            }

            sb.Append(string.Join(',', cells)).Append("\r\n");
        }

        // The byte order mark lets Excel open the file as UTF-8.
        return new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
    }

    private static string[] Row(int index, string type, string layer, params object?[] values)
    {
        var cells = new string[3 + values.Length];
        cells[0] = index.ToString(CultureInfo.InvariantCulture);
        cells[1] = type;
        cells[2] = Csv(layer);

        for (var i = 0; i < values.Length; i++)
        {
            cells[3 + i] = values[i] switch
            {
                null => string.Empty,
                double d => double.IsFinite(d) ? d.ToString("0.######", CultureInfo.InvariantCulture) : string.Empty,
                int n => n.ToString(CultureInfo.InvariantCulture),
                string s => Csv(s),
                _ => string.Empty
            };
        }

        return cells;
    }

    private static double PolylineLength(PolylineEntity poly)
    {
        var vertices = poly.Vertices;
        var segments = poly.IsClosed ? vertices.Count : vertices.Count - 1;
        var total = 0.0;

        for (var i = 0; i < segments; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % vertices.Count];
            var chord = a.Point.DistanceTo(b.Point);

            if (a.Bulge != 0 && TryBulgeArc(a.Point, b.Point, a.Bulge, out _, out var radius, out _, out var sweep))
            {
                total += radius * Math.Abs(sweep);
            }
            else
            {
                total += chord;
            }
        }

        return total;
    }

    // ---------------------------------------------------------------- helpers

    private static bool TryGetParameter(ConversionContext context, string key, out string value)
    {
        if (context.Parameters.TryGetValue(key, out var raw) && !string.IsNullOrWhiteSpace(raw))
        {
            value = raw.Trim();
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static bool TryParseSheet(string? text, out string name, out double width, out double height)
    {
        switch (text?.Trim().ToUpperInvariant())
        {
            case SheetSizes.A3:
                (name, width, height) = (SheetSizes.A3, 420.0, 297.0);
                return true;
            case SheetSizes.A2:
                (name, width, height) = (SheetSizes.A2, 594.0, 420.0);
                return true;
            case SheetSizes.A1:
                (name, width, height) = (SheetSizes.A1, 841.0, 594.0);
                return true;
            default:
                (name, width, height) = (string.Empty, 0.0, 0.0);
                return false;
        }
    }

    private static string F(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string StripControl(string text) =>
        new(text.Where(c => c >= ' ' || c == '\t').ToArray());

    private static string Xml(string text) => SecurityElement.Escape(StripControl(text)) ?? string.Empty;

    /// <summary>Quotes a CSV cell and neutralises spreadsheet formulas, because the drawing text is untrusted.</summary>
    private static string Csv(string text)
    {
        var value = StripControl(text);

        if (value.Length > 0 && (value[0] is '=' or '+' or '-' or '@' or '\t'))
        {
            value = "'" + value;
        }

        return value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }

    private static string SafeBaseName(string? originalFileName)
    {
        var name = Regex.Replace(
            Path.GetFileNameWithoutExtension(Path.GetFileName(originalFileName ?? string.Empty)),
            @"[^A-Za-z0-9_.\- ]+",
            "_");

        return name.Length == 0 ? "converted" : name;
    }
}
