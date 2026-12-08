using System.Text.RegularExpressions;
using CadToCode.Models.Dtos;
using netDxf;
using netDxf.Entities;

namespace CadToCode.Business.Services.Fabrication;

public sealed class GaParameterReader
{
    private const double LeaderTolerance = 150.0;
    private const double DimensionSearchLimit = 800.0;

    private static readonly (string Keyword, string Code, string Name, bool NeedsDiameter)[] KnownParts =
    {
        ("HUB", FabricationDrawingCodes.Hub, "HUB", false),
        ("IMPELLER", FabricationDrawingCodes.Impeller, "IMPELLER", false),
        ("DAMPER", FabricationDrawingCodes.InletDamper, "INLET DAMPER", true),
        ("FLEXIBLE", FabricationDrawingCodes.InletFlexible, "INLET FLEXIBLE BELLOW", true),
        ("SILENCER", FabricationDrawingCodes.OutletSilencer, "OUTLET SILENCER", true),
        ("BLOWER DETAIL", FabricationDrawingCodes.BlowerDetails, "BLOWER DETAILS", false)
    };

    private static readonly Regex DrawingNoRegex =
        new(@"DRG\.?\s*NO\.?\s*:?\s*([A-Za-z0-9\-\.]+)", RegexOptions.IgnoreCase);

    private static readonly Regex JobNoRegex = new(@"\bJ\d{4,6}\b", RegexOptions.IgnoreCase);

    public FabricationGaReadResult Read(DxfDocument document, int jobId)
    {
        var result = new FabricationGaReadResult { JobId = jobId };
        var entities = document.Entities.All.ToList();
        var leaders = entities.OfType<Leader>().Where(l => l.Vertexes.Count >= 2).ToList();
        var dimensions = entities.OfType<Dimension>().Where(IsInsideDiameter).ToList();

        foreach (var entity in entities)
        {
            string raw;
            Vector3 position;

            if (entity is MText mtext)
            {
                raw = mtext.Value ?? string.Empty;
                position = mtext.Position;
            }
            else if (entity is Text text)
            {
                raw = text.Value ?? string.Empty;
                position = text.Position;
            }
            else
            {
                continue;
            }

            var clean = Clean(raw);
            var drawing = DrawingNoRegex.Match(clean);
            if (!drawing.Success) continue;

            var label = DrawingNoRegex.Replace(clean, " ").ToUpperInvariant();
            var part = KnownParts.FirstOrDefault(p => label.Contains(p.Keyword));
            if (part.Code == null || result.Parts.Any(p => p.DrawingCode == part.Code)) continue;

            var drawingNo = drawing.Groups[1].Value.Trim().TrimEnd('.');

            if (result.JobNo.Length == 0)
            {
                var job = JobNoRegex.Match(drawingNo);
                if (job.Success) result.JobNo = job.Value.ToUpperInvariant();
            }

            var input = new FabricationPartInput
            {
                DrawingCode = part.Code,
                Name = part.Name,
                DrawingNo = drawingNo
            };

            if (part.NeedsDiameter)
            {
                var tip = LeaderTip(new Vector2(position.X, position.Y), leaders);
                var diameter = NearestDiameter(tip, dimensions);

                if (diameter.HasValue)
                {
                    input.Sizes[FabricationSizeKeys.InsideDiameter] = Math.Round(diameter.Value, 1);
                }
                else
                {
                    result.Warnings.Add($"{part.Name}: inside diameter was not found in the GA. Enter it manually.");
                }
            }

            result.Parts.Add(input);
        }

        AddMissingParts(result);
        result.Parts = result.Parts.OrderBy(p => p.DrawingCode, StringComparer.Ordinal).ToList();
        return result;
    }

    private static void AddMissingParts(FabricationGaReadResult result)
    {
        foreach (var part in KnownParts)
        {
            if (result.Parts.Any(p => p.DrawingCode == part.Code)) continue;

            result.Parts.Add(new FabricationPartInput
            {
                DrawingCode = part.Code,
                Name = part.Name,
                Include = false
            });

            result.Warnings.Add($"{part.Name}: no drawing callout in the GA. Tick it and enter the sizes if required.");
        }
    }

    private static bool IsInsideDiameter(Dimension dimension)
    {
        var text = (dimension.UserText ?? string.Empty).ToUpperInvariant();

        return text.Contains("I/S")
               && (text.Contains("%%C") || text.Contains('Ø') || text.Contains('∅'));
    }

    private static Vector2 LeaderTip(Vector2 textPosition, List<Leader> leaders)
    {
        var tip = textPosition;
        var best = LeaderTolerance;

        foreach (var leader in leaders)
        {
            var points = leader.Vertexes;
            var distance = SegmentDistance(textPosition, points[points.Count - 2], points[points.Count - 1]);

            if (distance > best) continue;

            best = distance;
            tip = points[0];
        }

        return tip;
    }

    private static double? NearestDiameter(Vector2 point, List<Dimension> dimensions)
    {
        double? value = null;
        var best = DimensionSearchLimit;

        foreach (var dimension in dimensions)
        {
            var distance = SegmentDistance(point, dimension.TextReferencePoint, dimension.TextReferencePoint);

            if (dimension is LinearDimension linear)
            {
                distance = Math.Min(distance,
                    SegmentDistance(point, linear.FirstReferencePoint, linear.SecondReferencePoint));
            }
            else if (dimension is AlignedDimension aligned)
            {
                distance = Math.Min(distance,
                    SegmentDistance(point, aligned.FirstReferencePoint, aligned.SecondReferencePoint));
            }

            if (distance >= best) continue;

            best = distance;
            value = dimension.Measurement;
        }

        return value;
    }

    private static double SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var length = dx * dx + dy * dy;
        var t = length == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length, 0, 1);
        var cx = a.X + t * dx - p.X;
        var cy = a.Y + t * dy - p.Y;
        return Math.Sqrt(cx * cx + cy * cy);
    }

    private static string Clean(string raw)
    {
        var text = raw.Replace("\\P", " ").Replace("\\~", " ");
        text = Regex.Replace(text, @"\\[A-Za-z][^;\\{}]*;", string.Empty);
        text = Regex.Replace(text, @"\\[LlOoKk]", string.Empty);
        text = text.Replace("{", string.Empty).Replace("}", string.Empty);
        return Regex.Replace(text, @"\s+", " ").Trim();
    }
}