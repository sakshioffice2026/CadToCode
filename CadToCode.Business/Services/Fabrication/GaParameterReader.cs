using System.Numerics;
using System.Text.RegularExpressions;
using CadToCode.Models.Dtos;
using netDxf;
using netDxf.Entities;
using Vector2 = netDxf.Vector2;
using Leader = netDxf.Entities.Leader;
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

    private const int MaxLabelLength = 45;

    private sealed record InsideDim(Dimension Dimension, double Value);

    private static readonly Regex DrawingNoRegex =
        new(@"DRG\.?\s*NO\.?\s*:?\s*([A-Za-z0-9\-\.]+)", RegexOptions.IgnoreCase);

    private static readonly Regex JobWithPartRegex =
    new(@"(?<![A-Za-z0-9])(J\d{4,6})-\d{2}(?![0-9])", RegexOptions.IgnoreCase);

    private static readonly Regex JobNoRegex =
        new(@"(?<![A-Za-z0-9])J\d{4,6}(?![0-9A-Za-z])", RegexOptions.IgnoreCase);

    private static readonly Regex InsideSizeRegex =
        new(@"I/S\s*(?<flange>FLANGE)?\s*(?:%%C|Ø|∅)?\s*(?<val><>|\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);

    private static readonly Regex HolesRegex =
        new(@"(\d+)\s*HOLES", RegexOptions.IgnoreCase);

    private static readonly Regex HubBoreRegex =
        new(@"HUB\s*BORE\s*(?:%%C|Ø|∅|DIA\.?)?\s*[:=\-]?\s*(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
    public FabricationGaReadResult Read(DxfDocument document, int jobId, string? sourceName = null)
    {
        var result = new FabricationGaReadResult { JobId = jobId };
        var entities = document.Entities.All.ToList();
        var leaders = entities.OfType<Leader>().Where(l => l.Vertexes.Count >= 2).ToList();
        var circles = entities.OfType<Circle>().ToList();
        var holeDims = entities.OfType<Dimension>()
            .Where(d => HolesRegex.IsMatch(d.UserText ?? string.Empty))
            .ToList();
        var dimensions = new List<InsideDim>();
        foreach (var dimension in entities.OfType<Dimension>())
        {
            var value = InsideValue(dimension);
            if (value.HasValue) dimensions.Add(new InsideDim(dimension, value.Value));
        }

        var labels = new List<(string Text, Vector2? Position)>();
        CollectLabels(entities, labels, true);
        foreach (var block in document.Blocks)
        {
            CollectLabels(block.Entities, labels, false);
        }

        foreach (var label in labels)
        {
            var job = JobWithPartRegex.Match(label.Text);
            if (!job.Success) continue;
            result.JobNo = job.Groups[1].Value.ToUpperInvariant();
            break;
        }

        if (result.JobNo.Length == 0)
        {
            foreach (var label in labels)
            {
                var job = JobNoRegex.Match(label.Text);
                if (!job.Success) continue;
                result.JobNo = job.Value.ToUpperInvariant();
                break;
            }
        }

        if (result.JobNo.Length == 0 && !string.IsNullOrWhiteSpace(sourceName))
        {
            var job = JobNoRegex.Match(Path.GetFileNameWithoutExtension(sourceName));
            if (job.Success) result.JobNo = job.Value.ToUpperInvariant();
        }

        if (result.JobNo.Length == 0)
        {
            result.Warnings.Add("Job no. was not found in the GA. Enter it manually.");
        }

        foreach (var part in KnownParts)
        {
            if (part.Code == FabricationDrawingCodes.BlowerDetails)
            {
                result.Parts.Add(new FabricationPartInput
                {
                    DrawingCode = part.Code,
                    Name = part.Name,
                    Include = true
                });
                continue;
            }

            var hits = labels
                .Where(l => l.Text.Length <= MaxLabelLength && LabelMatches(part.Keyword, l.Text.ToUpperInvariant()))
                .ToList();

            if (hits.Count == 0) continue;

            Vector2? labelPoint = null;
            foreach (var hit in hits)
            {
                if (!hit.Position.HasValue) continue;
                labelPoint = hit.Position;
                break;
            }

            var drawingNo = string.Empty;
            foreach (var label in labels)
            {
                if (!LabelMatches(part.Keyword, label.Text.ToUpperInvariant())) continue;
                var callout = DrawingNoRegex.Match(label.Text);
                if (!callout.Success) continue;
                drawingNo = callout.Groups[1].Value.Trim().TrimEnd('.');
                break;
            }

            var input = new FabricationPartInput
            {
                DrawingCode = part.Code,
                Name = part.Name,
                DrawingNo = drawingNo
            };

            if (part.NeedsDiameter)
            {
                double? diameter = null;

                if (labelPoint.HasValue)
                {
                    var tip = LeaderTip(labelPoint.Value, leaders);
                    diameter = NearestDiameter(tip, dimensions);
                }

                if (!diameter.HasValue)
                {
                    var anchorText = part.Code == FabricationDrawingCodes.OutletSilencer ? "OUTLET" : "INLET";

                    foreach (var anchor in labels)
                    {
                        if (!anchor.Position.HasValue) continue;
                        if (anchor.Text.Trim().ToUpperInvariant() != anchorText) continue;

                        diameter = NearestDiameter(anchor.Position.Value, dimensions);
                        if (!diameter.HasValue) continue;

                        result.Warnings.Add($"{part.Name}: inside diameter taken from the I/S dimension nearest the {anchorText} view text. Verify.");
                        break;
                    }
                }

                if (diameter.HasValue)
                {
                    input.Sizes[FabricationSizeKeys.InsideDiameter] = Math.Round(diameter.Value, 1);
                    ReadFlange(input, diameter.Value, circles, holeDims);
                }
                else
                {
                    input.Include = false;
                    result.Warnings.Add($"{part.Name}: label found, but inside diameter was not found near it. Enter it manually.");
                }


            }
            if (part.Code == FabricationDrawingCodes.Impeller)
            {
                var impellerSizes = ReadImpellerDiameters(document, entities);
                var distinctSizes = impellerSizes.Distinct().OrderBy(v => v).ToList();
                var ranked = impellerSizes
                    .GroupBy(v => v)
                    .Select(g => new { Size = g.Key, Count = g.Count() })
                    .OrderByDescending(g => g.Count)
                    .ThenBy(g => g.Size)
                    .ToList();

                if (distinctSizes.Count == 1)
                {
                    input.Sizes[FabricationSizeKeys.ImpellerOuterDiameter] = distinctSizes[0];
                }
                else if (ranked.Count > 1)
                {
                    var listed = string.Join(", ", ranked.Select(g =>
                        g.Size.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " (" + g.Count + " views)"));

                    if (ranked[0].Count > ranked[1].Count)
                    {
                        input.Sizes[FabricationSizeKeys.ImpellerOuterDiameter] = ranked[0].Size;
                        result.Warnings.Add($"Impeller outer diameter set to {ranked[0].Size.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} (most common view). Candidates: {listed}. Verify.");
                    }
                    else
                    {
                        result.Warnings.Add($"Impeller outer diameter candidates found in the GA: {listed}. Enter the correct one.");
                    }
                }
            }

            if (part.Code == FabricationDrawingCodes.Hub)
            {
                foreach (var note in labels)
                {
                    var bore = HubBoreRegex.Match(note.Text);
                    if (!bore.Success) continue;

                    if (!double.TryParse(bore.Groups[1].Value, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var boreValue) || boreValue <= 0) continue;

                    input.Sizes[FabricationSizeKeys.HubBore] = boreValue;
                    break;
                }
            }
            result.Parts.Add(input);
        }

        if (dimensions.Count > 0)
        {
            var candidates = dimensions
                .Select(d => Math.Round(d.Value, 1))
                .Distinct()
                .OrderBy(v => v)
                .Take(15)
                .Select(v => v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));

            result.Warnings.Add("I/S diameters found in the GA (candidates): " + string.Join(", ", candidates));
        }

        AddMissingParts(result);
        result.Parts = result.Parts.OrderBy(p => p.DrawingCode, StringComparer.Ordinal).ToList();
        return result;
    }
    private static readonly string[] ImpellerLayers = { "BACKPLATE", "SHROUD", "BLADE" };

    private static List<double> ReadImpellerDiameters(DxfDocument document, List<EntityObject> entities)
    {
        var lines = new List<(double MinX, double MinY, double MaxY)>();
        CollectImpellerLines(entities, lines);

        foreach (var block in document.Blocks)
        {
            CollectImpellerLines(block.Entities, lines);
        }

        var sizes = new List<double>();
        var ordered = lines.OrderBy(l => l.MinX).ToList();
        var start = 0;

        for (var i = 1; i <= ordered.Count; i++)
        {
            var split = i == ordered.Count || ordered[i].MinX - ordered[i - 1].MinX > 500.0;
            if (!split) continue;

            var cluster = ordered.Skip(start).Take(i - start).ToList();
            start = i;

            var span = cluster.Max(l => l.MaxY) - cluster.Min(l => l.MinY);
            if (span >= 50.0) sizes.Add(Math.Round(span, 1));
        }

        return sizes;
    }

    private static void CollectImpellerLines(
        IEnumerable<EntityObject> source,
        List<(double MinX, double MinY, double MaxY)> lines)
    {
        foreach (var line in source.OfType<Line>())
        {
            var layer = line.Layer?.Name ?? string.Empty;
            if (!ImpellerLayers.Contains(layer.ToUpperInvariant())) continue;

            lines.Add((
                Math.Min(line.StartPoint.X, line.EndPoint.X),
                Math.Min(line.StartPoint.Y, line.EndPoint.Y),
                Math.Max(line.StartPoint.Y, line.EndPoint.Y)));
        }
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

            result.Warnings.Add($"{part.Name}: no label found in the GA. Tick it and enter the sizes if required.");
        }
    }

    private static void ReadFlange(
        FabricationPartInput input,
        double insideDiameter,
        List<Circle> circles,
        List<Dimension> holeDims)
    {
        const double centreTolerance = 1.0;
        const double radiusTolerance = 0.6;
        const double maxFlangeWidth = 400.0;
        const double holeSearchLimit = 800.0;

        var insideRadius = insideDiameter / 2.0;

        foreach (var idCircle in circles.Where(c => Math.Abs(c.Radius - insideRadius) <= radiusTolerance))
        {
            var group = circles
                .Where(c => Math.Abs(c.Center.X - idCircle.Center.X) <= centreTolerance
                            && Math.Abs(c.Center.Y - idCircle.Center.Y) <= centreTolerance
                            && c.Radius > insideRadius + radiusTolerance
                            && c.Radius <= insideRadius + maxFlangeWidth)
                .ToList();

            if (group.Count < 2) continue;

            var pcdCircle = group.FirstOrDefault(c =>
                c.Linetype != null && c.Linetype.Name.Contains("CENTER", StringComparison.OrdinalIgnoreCase));
            if (pcdCircle == null) continue;

            var outerRadius = group.Where(c => c.Radius > pcdCircle.Radius + radiusTolerance)
                .Select(c => c.Radius)
                .DefaultIfEmpty(0.0)
                .Max();
            if (outerRadius <= 0) continue;

            input.Sizes[FabricationSizeKeys.FlangeInner] = Math.Round(idCircle.Radius * 2.0, 1);
            input.Sizes[FabricationSizeKeys.FlangePcd] = Math.Round(pcdCircle.Radius * 2.0, 1);
            input.Sizes[FabricationSizeKeys.FlangeOuter] = Math.Round(outerRadius * 2.0, 1);

            Dimension? holeDim = null;
            var best = holeSearchLimit;

            foreach (var p in circles.Where(c => Math.Abs(c.Radius - pcdCircle.Radius) <= radiusTolerance))
            {
                var centre = new Vector2(p.Center.X, p.Center.Y);

                foreach (var dim in holeDims)
                {
                    var distance = SegmentDistance(centre, dim.TextReferencePoint, dim.TextReferencePoint);
                    if (distance >= best) continue;

                    best = distance;
                    holeDim = dim;
                }
            }

            if (holeDim != null)
            {
                var holes = HolesRegex.Match(holeDim.UserText ?? string.Empty);
                if (holes.Success && int.TryParse(holes.Groups[1].Value, out var count) && count > 0)
                {
                    input.Sizes[FabricationSizeKeys.FlangeHoleCount] = count;
                }

                if (double.IsFinite(holeDim.Measurement) && holeDim.Measurement > 0)
                {
                    input.Sizes[FabricationSizeKeys.FlangeHoleDia] = Math.Round(holeDim.Measurement, 1);
                }
            }

            return;
        }
    }
    private static double? InsideValue(Dimension dimension)
    {
        var text = Clean(dimension.UserText ?? string.Empty).ToUpperInvariant();
        var match = InsideSizeRegex.Match(text);

        if (!match.Success || match.Groups["flange"].Success) return null;

        var token = match.Groups["val"].Value;

        if (token == "<>")
        {
            var measured = dimension.Measurement;
            return double.IsFinite(measured) && measured > 0 ? measured : null;
        }

        return double.TryParse(token, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var typed) && typed > 0
            ? typed
            : null;
    }

    private static void CollectLabels(
        IEnumerable<EntityObject> source,
        List<(string Text, Vector2? Position)> labels,
        bool topLevel)
    {
        foreach (var entity in source)
        {
            string raw;
            Vector2? position = null;

            if (entity is MText mtext)
            {
                raw = mtext.Value ?? string.Empty;
                if (topLevel) position = new Vector2(mtext.Position.X, mtext.Position.Y);
            }
            else if (entity is Text text)
            {
                raw = text.Value ?? string.Empty;
                if (topLevel) position = new Vector2(text.Position.X, text.Position.Y);
            }
            else
            {
                continue;
            }

            var clean = Clean(raw);
            if (clean.Length > 0) labels.Add((clean, position));
        }
    }

    private static bool LabelMatches(string keyword, string upperText) =>
        keyword == "HUB"
            ? Regex.IsMatch(upperText, @"\bHUB\b")
            : upperText.Contains(keyword);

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

    private static double? NearestDiameter(Vector2 point, List<InsideDim> dimensions)
    {
        double? value = null;
        var best = DimensionSearchLimit;

        foreach (var item in dimensions)
        {
            var dimension = item.Dimension;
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
            value = item.Value;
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