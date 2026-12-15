using System.Globalization;
using System.Text.RegularExpressions;
using CadToCode.Business.Interfaces;
using CadToCode.Database.Enums;
using CadToCode.Models.Enums;
using IxMilia.Dxf;
using netDxf;
using netDxf.Tables;
using netDxf.Units;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;

namespace CadToCode.Business.Conversion;

/// <summary>
/// Traces the vector paths and text of one PDF page into a DXF. The result is always Unverified.
/// A PDF point is 1/72 inch on paper. Real size is the paper size times the scale the user confirmed
/// (scale 1 means the PDF was printed at full size, scale 50 means 1:50).
/// </summary>
public sealed class PdfToDxfConverter : IFormatConverter
{
    public const string PageKey = "page";

    private const double MillimetersPerPoint = 25.4 / 72.0;
    private const int MaxVertices = 1_000_000;
    private const int MaxTextItems = 50_000;
    private const double MinSegmentMm = 1e-6;

    private const string StrokeLayer = "PDF_STROKE";
    private const string FillLayer = "PDF_FILL";
    private const string TextLayer = "PDF_TEXT";

    private readonly IFileStorageService _storage;

    public PdfToDxfConverter(IFileStorageService storage)
    {
        _storage = storage;
    }

    public string Key => "pdf-to-dxf";

    public bool CanConvert(FileKind source, TargetFormat target) =>
        source == FileKind.Pdf && target.IsDxf();

    public string? Validate(ConversionContext context)
    {
        if (!CanConvert(context.File.Kind, context.Target))
        {
            return "This converter writes DXF files from PDF files only.";
        }

        if (context.File.ScaleFactor is not > 0)
        {
            return "Confirm the drawing scale before converting. Use 1 when the PDF was printed at full size.";
        }

        if (context.Parameters.TryGetValue(PageKey, out var page) && !string.IsNullOrWhiteSpace(page)
            && (!int.TryParse(page.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1))
        {
            return "The page must be a whole number, starting at 1.";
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

        if (!TryGetVersion(context.Target, out var version))
        {
            return ConversionOutput.Failed("The target DXF version is not supported.");
        }

        var stream = await _storage.OpenReadAsync(context.File.StoredFilePath, cancellationToken);
        if (stream is null)
        {
            return ConversionOutput.Failed("The stored file could not be found.");
        }

        byte[] pdfBytes;
        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            pdfBytes = buffer.ToArray();
        }

        int? requestedPage = null;
        if (context.Parameters.TryGetValue(PageKey, out var pageText) && !string.IsNullOrWhiteSpace(pageText))
        {
            requestedPage = int.Parse(pageText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture);
        }

        var scale = (double)context.File.ScaleFactor!.Value;
        var baseName = SafeBaseName(context.File.OriginalFileName);

        try
        {
            return await Task.Run(
                () => Trace(pdfBytes, requestedPage, scale, version, baseName, cancellationToken),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ConversionOutput.Failed("The PDF could not be read. It may be damaged, encrypted or not a drawing.");
        }
    }

    private static ConversionOutput Trace(
        byte[] pdfBytes,
        int? requestedPage,
        double scale,
        DxfVersion version,
        string baseName,
        CancellationToken cancellationToken)
    {
        using var pdf = PdfDocument.Open(pdfBytes);

        if (pdf.NumberOfPages == 0)
        {
            return ConversionOutput.Failed("The PDF has no pages.");
        }

        if (requestedPage is null && pdf.NumberOfPages > 1)
        {
            return ConversionOutput.Failed($"This PDF has {pdf.NumberOfPages} pages. Choose the page to convert.");
        }

        var pageNumber = requestedPage ?? 1;
        if (pageNumber > pdf.NumberOfPages)
        {
            return ConversionOutput.Failed($"The PDF has only {pdf.NumberOfPages} pages.");
        }

        var page = pdf.GetPage(pageNumber);
        var k = MillimetersPerPoint * scale;
        var warnings = new List<string>();

        if (page.Rotation.Value != 0)
        {
            warnings.Add($"The page is rotated {page.Rotation.Value} degrees. The rotation was ignored.");
        }

        var document = new DxfDocument(version);
        document.DrawingVariables.InsUnits = DrawingUnits.Millimeters;

        var strokeLayer = new Layer(StrokeLayer);
        var fillLayer = new Layer(FillLayer);
        var textLayer = new Layer(TextLayer);

        var vertexBudget = 0;
        var lines = 0;
        var polylines = 0;
        var fillOnly = 0;
        var curves = 0;

        foreach (var path in page.Paths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (path.IsClipping && !path.IsStroked && !path.IsFilled)
            {
                continue;
            }

            var layer = path.IsStroked ? strokeLayer : fillLayer;

            foreach (var subpath in path)
            {
                var points = new List<Vector2>();
                var closed = false;

                foreach (var command in subpath.Commands)
                {
                    switch (command)
                    {
                        case PdfSubpath.Move move:
                            points.Add(ToMm(move.Location, k));
                            break;

                        case PdfSubpath.Line line:
                            if (points.Count == 0)
                            {
                                points.Add(ToMm(line.From, k));
                            }

                            points.Add(ToMm(line.To, k));
                            break;

                        case PdfSubpath.BezierCurve curve:
                            if (points.Count == 0)
                            {
                                points.Add(ToMm(curve.StartPoint, k));
                            }

                            Flatten(points, curve, k);
                            curves++;
                            break;

                        case PdfSubpath.Close:
                            closed = true;
                            break;
                    }
                }

                RemoveRepeats(points);

                if (closed && points.Count > 1 && Distance(points[0], points[^1]) < MinSegmentMm)
                {
                    points.RemoveAt(points.Count - 1);
                }

                if (points.Count < 2)
                {
                    continue;
                }

                vertexBudget += points.Count;
                if (vertexBudget > MaxVertices)
                {
                    return ConversionOutput.Failed("The PDF page is too complex to trace.");
                }

                if (points.Count == 2 && !closed)
                {
                    document.Entities.Add(new netDxf.Entities.Line(points[0], points[1]) { Layer = layer });
                    lines++;
                }
                else
                {
                    document.Entities.Add(new netDxf.Entities.Polyline2D(points, closed) { Layer = layer });
                    polylines++;
                }

                if (!path.IsStroked)
                {
                    fillOnly++;
                }
            }
        }

        var textCount = 0;
        foreach (var word in page.GetWords())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (textCount >= MaxTextItems)
            {
                warnings.Add($"Only the first {MaxTextItems} text items were traced.");
                break;
            }

            var text = StripControl(word.Text);
            if (text.Length == 0 || word.Letters.Count == 0)
            {
                continue;
            }

            var height = word.Letters[0].PointSize * k;
            var position = ToMm(word.BoundingBox.BottomLeft, k);

            if (!double.IsFinite(height) || height <= 0 || !double.IsFinite(position.X) || !double.IsFinite(position.Y))
            {
                continue;
            }

            document.Entities.Add(new netDxf.Entities.Text(text, position, height) { Layer = textLayer });
            textCount++;
        }

        if (lines + polylines + textCount == 0)
        {
            return ConversionOutput.Failed(
                "No vector lines or text were found on this page. A scanned PDF is an image; upload it as an image instead.");
        }

        warnings.Add(
            $"Traced from a PDF page. This result is Unverified. Paper size times a scale of {scale:0.####} was used for real size.");

        if (curves > 0)
        {
            warnings.Add($"{curves} curves were approximated by short line segments.");
        }

        if (fillOnly > 0)
        {
            warnings.Add($"{fillOnly} filled shapes were traced as outlines on layer {FillLayer}. Delete that layer if they are background.");
        }

        if (textCount > 0)
        {
            warnings.Add("Text was traced without rotation, font or exact size.");
        }

        using var output = new MemoryStream();
        if (!document.Save(output))
        {
            return ConversionOutput.Failed("The DXF file could not be written.");
        }

        var bytes = output.ToArray();
        if (bytes.Length == 0)
        {
            return ConversionOutput.Failed("The DXF file could not be written.");
        }

        return new ConversionOutput
        {
            Success = true,
            OutputFileName = $"{baseName}_traced.dxf",
            OutputBytes = bytes,
            IsVerified = false,
            Warnings = warnings
        };
    }

    private static Vector2 ToMm(PdfPoint point, double k) => new(point.X * k, point.Y * k);

    private static void Flatten(List<Vector2> points, PdfSubpath.BezierCurve curve, double k)
    {
        var p0 = ToMm(curve.StartPoint, k);
        var p1 = ToMm(curve.FirstControlPoint, k);
        var p2 = ToMm(curve.SecondControlPoint, k);
        var p3 = ToMm(curve.EndPoint, k);

        var controlLength = Distance(p0, p1) + Distance(p1, p2) + Distance(p2, p3);
        var steps = Math.Clamp((int)Math.Ceiling(Math.Sqrt(controlLength / 0.5)), 4, 48);

        for (var i = 1; i <= steps; i++)
        {
            var t = (double)i / steps;
            var u = 1.0 - t;
            var a = u * u * u;
            var b = 3.0 * u * u * t;
            var c = 3.0 * u * t * t;
            var d = t * t * t;

            points.Add(new Vector2(
                a * p0.X + b * p1.X + c * p2.X + d * p3.X,
                a * p0.Y + b * p1.Y + c * p2.Y + d * p3.Y));
        }
    }

    private static void RemoveRepeats(List<Vector2> points)
    {
        for (var i = points.Count - 1; i > 0; i--)
        {
            if (!double.IsFinite(points[i].X) || !double.IsFinite(points[i].Y) || Distance(points[i], points[i - 1]) < MinSegmentMm)
            {
                points.RemoveAt(i);
            }
        }
    }

    private static double Distance(Vector2 a, Vector2 b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static bool TryGetVersion(TargetFormat target, out DxfVersion version)
    {
        switch (target)
        {
            case TargetFormat.DxfR12:
                version = DxfVersion.AutoCad12;
                return true;
            case TargetFormat.DxfR2000:
                version = DxfVersion.AutoCad2000;
                return true;
            case TargetFormat.DxfR2007:
                version = DxfVersion.AutoCad2007;
                return true;
            case TargetFormat.DxfR2010:
                version = DxfVersion.AutoCad2010;
                return true;
            case TargetFormat.DxfR2018:
                version = DxfVersion.AutoCad2018;
                return true;
            default:
                version = DxfVersion.Unknown;
                return false;
        }
    }

    private static string StripControl(string? text) =>
        new((text ?? string.Empty).Where(c => c >= ' ').ToArray());

    private static string SafeBaseName(string? originalFileName)
    {
        var name = Regex.Replace(
            Path.GetFileNameWithoutExtension(Path.GetFileName(originalFileName ?? string.Empty)),
            @"[^A-Za-z0-9_.\- ]+",
            "_");

        return name.Length == 0 ? "converted" : name;
    }
}
