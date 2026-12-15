using CadToCode.Business.Geometry;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;

namespace CadToCode.Business.Viewer;

/// <summary>
/// Reads the vector paths and words of one PDF page into a drawing, in millimetres at paper size (1:1).
/// Used only to look at a PDF page. The result is never Verified.
/// </summary>
public static class PdfPageReader
{
    private const double MillimetersPerPoint = 25.4 / 72.0;
    private const int MaxVertices = 1_000_000;
    private const int MaxTextItems = 50_000;
    private const int CurveSteps = 24;
    private const double MinSegmentMm = 1e-6;

    private const string StrokeLayer = "PDF_STROKE";
    private const string FillLayer = "PDF_FILL";
    private const string TextLayer = "PDF_TEXT";

    public static int CountPages(byte[] pdfBytes)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);

        using var pdf = PdfDocument.Open(pdfBytes);
        return pdf.NumberOfPages;
    }

    public static CadDocument Read(byte[] pdfBytes, int pageNumber)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);

        using var pdf = PdfDocument.Open(pdfBytes);

        if (pageNumber < 1 || pageNumber > pdf.NumberOfPages)
        {
            throw new InvalidOperationException($"The PDF has only {pdf.NumberOfPages} pages.");
        }

        var page = pdf.GetPage(pageNumber);
        var document = new CadDocument();

        document.Tolerance = TolerancePolicy.FromExtents(
            page.Width * MillimetersPerPoint,
            page.Height * MillimetersPerPoint);

        var vertexBudget = 0;
        var curves = 0;
        var fillOnly = 0;

        foreach (var path in page.ExperimentalAccess.Paths)
        {
            if (path.IsClipping && !path.IsStroked && !path.IsFilled)
            {
                continue;
            }

            var layer = path.IsStroked ? StrokeLayer : FillLayer;

            foreach (var subpath in path)
            {
                var points = new List<Point2>();
                var closed = false;

                foreach (var command in subpath.Commands)
                {
                    switch (command)
                    {
                        case PdfSubpath.Move move:
                            points.Add(ToMm(move.Location));
                            break;

                        case PdfSubpath.Line line:
                            if (points.Count == 0)
                            {
                                points.Add(ToMm(line.From));
                            }

                            points.Add(ToMm(line.To));
                            break;

                        case PdfSubpath.BezierCurve curve:
                            if (points.Count == 0)
                            {
                                points.Add(ToMm(curve.StartPoint));
                            }

                            foreach (var segment in curve.ToLines(CurveSteps))
                            {
                                points.Add(ToMm(segment.To));
                            }

                            curves++;
                            break;

                        case PdfSubpath.Close:
                            closed = true;
                            break;
                    }
                }

                RemoveRepeats(points);

                if (closed && points.Count > 1 && points[0].DistanceTo(points[^1]) < MinSegmentMm)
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
                    throw new InvalidOperationException("The PDF page is too complex to display.");
                }

                if (points.Count == 2 && !closed)
                {
                    document.Add(new LineEntity(layer, points[0], points[1]));
                }
                else
                {
                    document.Add(new PolylineEntity(
                        layer,
                        points.Select(p => new PolyVertex(p, 0d)).ToArray(),
                        closed));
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
            if (textCount >= MaxTextItems)
            {
                document.Warnings.Add($"Only the first {MaxTextItems} text items are shown.");
                break;
            }

            var text = new string((word.Text ?? string.Empty).Where(c => c >= ' ').ToArray());

            if (text.Length == 0 || word.Letters.Count == 0)
            {
                continue;
            }

            var height = word.Letters[0].PointSize * MillimetersPerPoint;
            var position = ToMm(word.BoundingBox.BottomLeft);

            if (!double.IsFinite(height) || height <= 0
                || !double.IsFinite(position.X) || !double.IsFinite(position.Y))
            {
                continue;
            }

            document.Add(new TextEntity(TextLayer, position, text, height));
            textCount++;
        }

        if (document.Entities.Count == 0)
        {
            throw new InvalidOperationException(
                "No vector lines or text were found on this page. A scanned PDF is an image; upload it as an image instead.");
        }

        document.Warnings.Add(
            "PDF pages are shown as vector paths at paper size (1:1). This view is Unverified.");

        if (page.Rotation.Value != 0)
        {
            document.Warnings.Add(
                $"The page is rotated {page.Rotation.Value} degrees. The rotation is ignored.");
        }

        if (curves > 0)
        {
            document.Warnings.Add($"{curves} curves are shown as short line segments.");
        }

        if (fillOnly > 0)
        {
            document.Warnings.Add($"{fillOnly} filled shapes are shown as outlines on layer {FillLayer}.");
        }

        return document;
    }

    private static Point2 ToMm(PdfPoint point) =>
        new(point.X * MillimetersPerPoint, point.Y * MillimetersPerPoint);

    private static void RemoveRepeats(List<Point2> points)
    {
        for (var i = points.Count - 1; i > 0; i--)
        {
            if (!double.IsFinite(points[i].X)
                || !double.IsFinite(points[i].Y)
                || points[i].DistanceTo(points[i - 1]) < MinSegmentMm)
            {
                points.RemoveAt(i);
            }
        }
    }
}
