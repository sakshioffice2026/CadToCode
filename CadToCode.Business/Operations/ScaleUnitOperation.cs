using System.Globalization;
using CadToCode.Business.Geometry;
using CadToCode.Business.Interfaces;
using CadToCode.Database.Enums;
using CadToCode.Models.Constants;
using CadToCode.Models.Dtos;
using netDxf;
using netDxf.Units;
using DxfDimension = netDxf.Entities.Dimension;
using DxfHatch = netDxf.Entities.Hatch;
using DxfInsert = netDxf.Entities.Insert;
using DxfMText = netDxf.Entities.MText;
using DxfText = netDxf.Entities.Text;

namespace CadToCode.Business.Operations;

/// <summary>
/// Rescales a DXF and converts its unit. Geometry, text, hatch patterns, linetype patterns and
/// dimension styles are multiplied by the same factor. Extents are measured before and after.
/// </summary>
public sealed class ScaleUnitOperation : IOperation
{
    private const double MinimumFactor = 1e-6;
    private const double MaximumFactor = 1e6;
    private const double RelativeCheck = 1e-6;

    private static readonly string[] Units = { "Millimeter", "Centimeter", "Meter", "Inch", "Foot" };

    private readonly IFileStorageService _storage;
    private readonly IDxfCompatibilityService _compatibility;
    private readonly IUnitResolver _units;
    private readonly DxfDocumentReader _reader;

    public ScaleUnitOperation(
        IFileStorageService storage,
        IDxfCompatibilityService compatibility,
        IUnitResolver units,
        DxfDocumentReader reader)
    {
        _storage = storage;
        _compatibility = compatibility;
        _units = units;
        _reader = reader;
    }

    public string Key => OperationKeys.ScaleUnit;

    public string DisplayName => "Scale and unit";

    public IReadOnlyCollection<FileKind> SupportedKinds { get; } = new[] { FileKind.Dxf };

    public IReadOnlyList<OperationInputSpec> GetInputs(FileKind kind) => new[]
    {
        new OperationInputSpec
        {
            Key = OperationParameterKeys.TargetUnit,
            Label = "Unit of the new drawing",
            Type = OperationInputType.Choice,
            Required = true,
            Choices = Units
        },
        new OperationInputSpec
        {
            Key = OperationParameterKeys.TargetScale,
            Label = "Scale multiplier",
            Type = OperationInputType.Number,
            Required = true,
            Hint = "Applied to geometry, text, hatch, linetype and dimensions together. Enter 1 to change the unit only."
        }
    };

    public string? Validate(OperationContext context)
    {
        if (!context.HasGeometry)
        {
            return "The drawing could not be read.";
        }

        if (!TryGetFactor(context, out var factor, out _, out var error))
        {
            return error;
        }

        if (Math.Abs(factor - 1.0) < 1e-12)
        {
            return "Nothing to change. The unit is the same and the scale multiplier is 1.";
        }

        if (factor < MinimumFactor || factor > MaximumFactor)
        {
            return "The combined scale is outside the supported range.";
        }

        return null;
    }

    public async Task<OperationOutcome> ExecuteAsync(OperationContext context, CancellationToken cancellationToken = default)
    {
        var before = context.Document;
        string? error = null;
        if (before is null
            || !TryGetFactor(context, out var factor, out var targetUnit, out error)
            || !_units.TryGetMillimetersPerUnit(targetUnit, out var targetMm))
        {
            return OperationOutcome.Failed(error ?? "The drawing could not be read.");
        }

        var multiplier = context.Request.GetDouble(OperationParameterKeys.TargetScale)!.Value;

        var stream = await _storage.OpenReadAsync(context.File.StoredFilePath, cancellationToken);
        if (stream is null)
        {
            return OperationOutcome.Failed("The stored file could not be found.");
        }

        DxfDocument? document;
        await using (stream)
        {
            using var prepared = await _compatibility.PrepareAsync(stream, cancellationToken);
            if (prepared.IsDwg)
            {
                return OperationOutcome.Failed("DWG is a closed format. Convert the file to DXF first.");
            }

            prepared.Stream.Position = 0;

            try
            {
                document = DxfDocument.Load(prepared.Stream);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return OperationOutcome.Failed("The DXF file could not be rewritten.");
            }
        }

        if (document is null)
        {
            return OperationOutcome.Failed("The DXF file could not be rewritten.");
        }

        var entities = document.Entities.All.ToList();

        var texts = entities.OfType<DxfText>().Select(t => (Item: t, Height: t.Height)).ToList();
        var mtexts = entities.OfType<DxfMText>().Select(t => (Item: t, Height: t.Height, Width: t.RectangleWidth)).ToList();
        var hatches = entities.OfType<DxfHatch>().Select(h => (Item: h, Scale: h.Pattern.Scale)).ToList();
        var linetypeScales = entities.Select(e => (Item: e, Scale: e.LinetypeScale)).ToList();
        var dimensions = entities.OfType<DxfDimension>().ToList();
        var inserts = entities.OfType<DxfInsert>().ToList();
        var styleScales = document.DimensionStyles.Select(s => (Item: s, Scale: s.DimScaleOverall)).ToList();

        var nonUniformInserts = inserts.Count(i => !IsUniform(i.Scale.X, i.Scale.Y, i.Scale.Z));
        var overriddenDimensions = dimensions.Count(d => d.StyleOverrides.Count > 0);

        var matrix = new Matrix3(factor, 0, 0, 0, factor, 0, 0, 0, factor);
        foreach (var entity in entities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            entity.TransformBy(matrix, Vector3.Zero);
        }

        // Values are set from the recorded originals so the result does not depend on what TransformBy already changed.
        foreach (var (item, height) in texts)
        {
            item.Height = height * factor;
        }

        foreach (var (item, height, width) in mtexts)
        {
            item.Height = height * factor;
            if (width > 0)
            {
                item.RectangleWidth = width * factor;
            }
        }

        foreach (var (item, scale) in hatches)
        {
            item.Pattern.Scale = scale * factor;
        }

        foreach (var (item, scale) in linetypeScales)
        {
            item.LinetypeScale = scale * factor;
        }

        foreach (var (item, scale) in styleScales)
        {
            item.DimScaleOverall = scale * factor;
        }

        document.DrawingVariables.InsUnits = ToDrawingUnits(targetUnit);

        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            document.Save(buffer);
            bytes = buffer.ToArray();
        }

        CadDocument after;
        DxfDocument? reloaded;
        try
        {
            using var readBack = new MemoryStream(bytes);
            after = await _reader.ReadAsync(readBack, targetMm, cancellationToken);
            reloaded = DxfDocument.Load(new MemoryStream(bytes));
        }
        catch (InvalidOperationException)
        {
            return OperationOutcome.Failed("The scaled file could not be read back, so it was not saved.");
        }

        if (reloaded is null)
        {
            return OperationOutcome.Failed("The scaled file could not be read back, so it was not saved.");
        }

        var result = new OperationResultDto
        {
            Success = true,
            Operation = DisplayName,
            FileId = context.File.Id,
            Columns = new List<string> { "Item", "Before", "After" },
            Warnings = before.Warnings.ToList()
        };

        var beforeBox = Measure(before);
        var afterBox = Measure(after);
        var expectedWidth = beforeBox.Width * multiplier;
        var expectedHeight = beforeBox.Height * multiplier;
        var extentTolerance = before.Tolerance.Distance * Math.Max(1.0, multiplier)
                              + RelativeCheck * Math.Max(expectedWidth, expectedHeight);

        var extentsMatch = Math.Abs(afterBox.Width - expectedWidth) <= extentTolerance
                           && Math.Abs(afterBox.Height - expectedHeight) <= extentTolerance;

        var beforeCounts = CountByType(before);
        var afterCounts = CountByType(after);
        var countsMatch = beforeCounts.Count == afterCounts.Count
                          && beforeCounts.All(p => afterCounts.TryGetValue(p.Key, out var n) && n == p.Value);

        var beforeText = before.Entities.OfType<TextEntity>().Select(t => t.Height).ToList();
        var afterText = after.Entities.OfType<TextEntity>().Select(t => t.Height).ToList();
        var textMatch = beforeText.Count == afterText.Count && ScaledMatch(beforeText, afterText, multiplier);

        var reloadedEntities = reloaded.Entities.All.ToList();
        var hatchMatch = ScaledMatch(
            hatches.Select(h => h.Scale).ToList(),
            reloadedEntities.OfType<DxfHatch>().Select(h => h.Pattern.Scale).ToList(),
            factor);
        var linetypeMatch = ScaledMatch(
            linetypeScales.Select(l => l.Scale).ToList(),
            reloadedEntities.Select(e => e.LinetypeScale).ToList(),
            factor);
        var styleMatch = ScaledMatch(
            styleScales.Select(s => s.Scale).ToList(),
            reloaded.DimensionStyles.Select(s => s.DimScaleOverall).ToList(),
            factor);
        var annotationCountsMatch =
            reloadedEntities.OfType<DxfText>().Count() == texts.Count
            && reloadedEntities.OfType<DxfMText>().Count() == mtexts.Count
            && reloadedEntities.OfType<DxfHatch>().Count() == hatches.Count
            && reloadedEntities.OfType<DxfDimension>().Count() == dimensions.Count;

        result.Rows.Add(new List<string> { "Unit", context.File.ConfirmedUnit ?? string.Empty, targetUnit });
        result.Rows.Add(new List<string> { "Scale applied to coordinates", "1", Format(factor) });
        result.Rows.Add(new List<string> { "Width (mm)", Format(beforeBox.Width), Format(afterBox.Width) });
        result.Rows.Add(new List<string> { "Height (mm)", Format(beforeBox.Height), Format(afterBox.Height) });
        result.Rows.Add(new List<string> { "Entities", before.Entities.Count.ToString(CultureInfo.InvariantCulture), after.Entities.Count.ToString(CultureInfo.InvariantCulture) });
        result.Rows.Add(new List<string> { "Text items", texts.Count + mtexts.Count > 0 ? (texts.Count + mtexts.Count).ToString(CultureInfo.InvariantCulture) : "0", (reloadedEntities.OfType<DxfText>().Count() + reloadedEntities.OfType<DxfMText>().Count()).ToString(CultureInfo.InvariantCulture) });
        result.Rows.Add(new List<string> { "Hatches", hatches.Count.ToString(CultureInfo.InvariantCulture), reloadedEntities.OfType<DxfHatch>().Count().ToString(CultureInfo.InvariantCulture) });
        result.Rows.Add(new List<string> { "Dimensions", dimensions.Count.ToString(CultureInfo.InvariantCulture), reloadedEntities.OfType<DxfDimension>().Count().ToString(CultureInfo.InvariantCulture) });

        result.Checks.Add(new OperationCheckDto
        {
            Name = "Extents scale as expected",
            Passed = extentsMatch,
            Detail = $"Expected {Format(expectedWidth)} x {Format(expectedHeight)} mm, found {Format(afterBox.Width)} x {Format(afterBox.Height)} mm"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Entity counts unchanged",
            Passed = countsMatch,
            Detail = countsMatch ? "Same entities by type before and after" : "Entity counts differ after scaling"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Text height scaled with geometry",
            Passed = textMatch,
            Detail = $"{beforeText.Count} text items compared"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Hatch patterns scaled with geometry",
            Passed = hatchMatch,
            Detail = $"{hatches.Count} hatches compared"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Linetype patterns scaled with geometry",
            Passed = linetypeMatch,
            Detail = $"{linetypeScales.Count} entities compared"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Dimension styles scaled with geometry",
            Passed = styleMatch && annotationCountsMatch,
            Detail = $"{dimensions.Count} dimensions, {styleScales.Count} dimension styles"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Uniform scale in blocks",
            Passed = nonUniformInserts == 0,
            Detail = $"{nonUniformInserts} block insertions have unequal X, Y or Z scale"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Dimensions follow their style",
            Passed = overriddenDimensions == 0,
            Detail = $"{overriddenDimensions} dimensions override their style, so their text and arrows were not rescaled"
        });

        result.Warnings.Add("Only model space is scaled.");

        if (inserts.Count > 0)
        {
            result.Warnings.Add("Block contents follow the block insertion scale. Linetype patterns inside blocks are not changed.");
        }

        if (nonUniformInserts > 0)
        {
            result.Warnings.Add("Some blocks are already scaled unevenly. They keep their proportions but were not corrected.");
        }

        result.IsVerified = context.File.Kind == FileKind.Dxf && result.Checks.All(c => c.Passed);

        if (!result.IsVerified)
        {
            result.Warnings.Add("At least one check failed. Do not use this output without reviewing it.");
        }

        var stem = Path.GetFileNameWithoutExtension(context.File.OriginalFileName);
        return new OperationOutcome
        {
            Result = result,
            OutputFileName = (string.IsNullOrWhiteSpace(stem) ? "drawing" : stem) + "-scaled.dxf",
            OutputBytes = bytes
        };
    }

    private bool TryGetFactor(OperationContext context, out double factor, out string targetUnit, out string? error)
    {
        factor = 0;
        targetUnit = string.Empty;
        error = null;

        var unit = context.Request.GetString(OperationParameterKeys.TargetUnit);
        var multiplier = context.Request.GetDouble(OperationParameterKeys.TargetScale);

        if (unit is null || multiplier is not > 0)
        {
            error = "Unit and scale multiplier are required.";
            return false;
        }

        var canonical = Units.FirstOrDefault(u => string.Equals(u, unit, StringComparison.OrdinalIgnoreCase));
        if (canonical is null || !_units.TryGetMillimetersPerUnit(canonical, out var targetMm) || targetMm <= 0)
        {
            error = "Choose a supported unit.";
            return false;
        }

        if (!context.HasConfirmedUnits)
        {
            error = "Confirm units and scale before running an operation.";
            return false;
        }

        targetUnit = canonical;
        factor = context.MillimetersPerUnit / targetMm * multiplier.Value;
        return true;
    }

    private static bool IsUniform(double x, double y, double z)
    {
        var limit = 1e-9 * Math.Max(1.0, Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))));
        return Math.Abs(x - y) <= limit && Math.Abs(x - z) <= limit;
    }

    private static bool ScaledMatch(IReadOnlyList<double> original, IReadOnlyList<double> found, double factor)
    {
        if (original.Count != found.Count)
        {
            return false;
        }

        var expected = original.Select(v => v * factor).OrderBy(v => v).ToList();
        var actual = found.OrderBy(v => v).ToList();

        for (var i = 0; i < expected.Count; i++)
        {
            var limit = 1e-9 + RelativeCheck * Math.Abs(expected[i]);
            if (Math.Abs(expected[i] - actual[i]) > limit)
            {
                return false;
            }
        }

        return true;
    }

    private static DrawingUnits ToDrawingUnits(string unit) => unit switch
    {
        "Centimeter" => DrawingUnits.Centimeters,
        "Meter" => DrawingUnits.Meters,
        "Inch" => DrawingUnits.Inches,
        "Foot" => DrawingUnits.Feet,
        _ => DrawingUnits.Millimeters
    };

    private static Dictionary<string, int> CountByType(CadDocument document)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entity in document.Entities)
        {
            var name = entity.GetType().Name;
            counts[name] = counts.TryGetValue(name, out var n) ? n + 1 : 1;
        }

        return counts;
    }

    private static (double Width, double Height) Measure(CadDocument document)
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
                case TextEntity text:
                    Include(text.Position);
                    break;
            }
        }

        return maxX >= minX ? (maxX - minX, maxY - minY) : (0, 0);
    }

    private static string Format(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
