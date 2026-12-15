using System.Globalization;
using CadToCode.Business.Geometry;
using CadToCode.Business.Interfaces;
using CadToCode.Database.Enums;
using CadToCode.Models.Constants;
using CadToCode.Models.Dtos;
using netDxf;
using DxfDimensionStyle = netDxf.Tables.DimensionStyle;
using DxfLayer = netDxf.Tables.Layer;
using DxfLinearDimension = netDxf.Entities.LinearDimension;
using DxfText = netDxf.Entities.Text;

namespace CadToCode.Business.Operations;

/// <summary>
/// Adds the overall width and height dimensions of the drawing and the notes the user typed.
/// Nothing is measured or written that the user did not ask for. Original geometry is not changed.
/// </summary>
public sealed class DimensionsNotesOperation : IOperation
{
    private const string DimensionLayerName = "DIMENSIONS";
    private const string NotesLayerName = "NOTES";
    private const string StyleName = "LINEWORK";

    private const int MaxNoteLines = 10;
    private const int MaxNoteLength = 80;

    private readonly IFileStorageService _storage;
    private readonly IDxfCompatibilityService _compatibility;
    private readonly DxfDocumentReader _reader;

    public DimensionsNotesOperation(
        IFileStorageService storage,
        IDxfCompatibilityService compatibility,
        DxfDocumentReader reader)
    {
        _storage = storage;
        _compatibility = compatibility;
        _reader = reader;
    }

    public string Key => OperationKeys.DimensionsNotes;

    public string DisplayName => "Dimensions and notes";

    public IReadOnlyCollection<FileKind> SupportedKinds { get; } = new[] { FileKind.Dxf };

    public IReadOnlyList<OperationInputSpec> GetInputs(FileKind kind) => new[]
    {
        new OperationInputSpec
        {
            Key = OperationParameterKeys.Notes,
            Label = "Notes",
            Type = OperationInputType.Text,
            Required = false,
            Hint = $"One note per line, up to {MaxNoteLines} lines of {MaxNoteLength} characters. Leave empty to add only the overall dimensions."
        }
    };

    public string? Validate(OperationContext context)
    {
        if (!context.HasGeometry)
        {
            return "The drawing could not be read.";
        }

        return Plan(context, out _, out var error) ? null : error;
    }

    public async Task<OperationOutcome> ExecuteAsync(OperationContext context, CancellationToken cancellationToken = default)
    {
        var before = context.Document;
        string? error = null;
        if (before is null || !Plan(context, out var plan, out error))
        {
            return OperationOutcome.Failed(error ?? "The drawing could not be read.");
        }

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

        if (document.Layers.Contains(DimensionLayerName) || document.Layers.Contains(NotesLayerName))
        {
            return OperationOutcome.Failed($"The drawing already has a {DimensionLayerName} or {NotesLayerName} layer.");
        }

        var mmPerUnit = context.MillimetersPerUnit;
        var textHeight = plan.TextHeightMm / mmPerUnit;
        var offset = plan.OffsetMm / mmPerUnit;

        var minX = plan.MinX / mmPerUnit;
        var minY = plan.MinY / mmPerUnit;
        var maxX = plan.MaxX / mmPerUnit;
        var maxY = plan.MaxY / mmPerUnit;

        var dimensionLayer = new DxfLayer(DimensionLayerName);
        var style = new DxfDimensionStyle(StyleName);
        style.DimScaleOverall = textHeight / style.TextHeight;

        var expected = new List<(string Name, double Millimeters)>();

        // A negative offset puts the horizontal dimension below the drawing and the vertical one to its right.
        if (plan.WidthMm > 0)
        {
            var width = new DxfLinearDimension(new Vector2(minX, minY), new Vector2(maxX, minY), -offset, 0.0)
            {
                Layer = dimensionLayer,
                Style = style
            };
            document.Entities.Add(width);
            expected.Add(("Overall width", plan.WidthMm));
        }

        if (plan.HeightMm > 0)
        {
            var height = new DxfLinearDimension(new Vector2(maxX, minY), new Vector2(maxX, maxY), -offset, 90.0)
            {
                Layer = dimensionLayer,
                Style = style
            };
            document.Entities.Add(height);
            expected.Add(("Overall height", plan.HeightMm));
        }

        if (plan.Notes.Count > 0)
        {
            var notesLayer = new DxfLayer(NotesLayerName);
            var step = textHeight * 1.8;
            var y = minY - offset - textHeight * 3;

            foreach (var note in plan.Notes)
            {
                document.Entities.Add(new DxfText(note, new Vector2(minX, y), textHeight) { Layer = notesLayer });
                y -= step;
            }
        }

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
            after = await _reader.ReadAsync(readBack, mmPerUnit, cancellationToken);
            reloaded = DxfDocument.Load(new MemoryStream(bytes));
        }
        catch (InvalidOperationException)
        {
            return OperationOutcome.Failed("The new file could not be read back, so it was not saved.");
        }

        if (reloaded is null)
        {
            return OperationOutcome.Failed("The new file could not be read back, so it was not saved.");
        }

        var tolerance = before.Tolerance.Distance;
        var original = after.Entities.Where(e => !IsAdded(e)).ToList();

        var beforeCounts = CountByType(before.Entities);
        var originalCounts = CountByType(original);
        var beforeBox = Measure(before.Entities);
        var originalBox = Measure(original);
        var unchanged = beforeCounts.Count == originalCounts.Count
                        && beforeCounts.All(p => originalCounts.TryGetValue(p.Key, out var n) && n == p.Value)
                        && Near(beforeBox.MinX, originalBox.MinX, tolerance)
                        && Near(beforeBox.MinY, originalBox.MinY, tolerance)
                        && Near(beforeBox.MaxX, originalBox.MaxX, tolerance)
                        && Near(beforeBox.MaxY, originalBox.MaxY, tolerance);

        var measured = reloaded.Entities.All
            .OfType<DxfLinearDimension>()
            .Select(d => d.Measurement * mmPerUnit)
            .OrderBy(v => v)
            .ToList();
        var wanted = expected.Select(e => e.Millimeters).OrderBy(v => v).ToList();
        var dimensionsMatch = measured.Count == wanted.Count;
        for (var i = 0; dimensionsMatch && i < wanted.Count; i++)
        {
            dimensionsMatch = Near(measured[i], wanted[i], tolerance);
        }

        var writtenNotes = after.Entities
            .OfType<TextEntity>()
            .Where(t => string.Equals(t.Layer, NotesLayerName, StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Value)
            .ToList();
        var notesMatch = writtenNotes.Count == plan.Notes.Count
                         && plan.Notes.All(n => writtenNotes.Contains(n, StringComparer.Ordinal));

        var result = new OperationResultDto
        {
            Success = true,
            Operation = DisplayName,
            FileId = context.File.Id,
            Columns = new List<string> { "Item", "Value" },
            Warnings = before.Warnings.ToList()
        };

        foreach (var (name, millimeters) in expected)
        {
            result.Rows.Add(new List<string> { name, Format(millimeters) + " mm" });
        }

        for (var i = 0; i < plan.Notes.Count; i++)
        {
            result.Rows.Add(new List<string> { $"Note {(i + 1).ToString(CultureInfo.InvariantCulture)}", plan.Notes[i] });
        }

        result.Rows.Add(new List<string> { "Text height", Format(plan.TextHeightMm) + " mm" });

        result.Checks.Add(new OperationCheckDto
        {
            Name = "Original geometry unchanged",
            Passed = unchanged,
            Detail = unchanged ? "Same entities and extents as the source" : "Entities or extents differ from the source"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Dimension values match the drawing extents",
            Passed = dimensionsMatch,
            Detail = $"{measured.Count} of {wanted.Count} dimensions found in the saved file with the expected value"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Notes written as typed",
            Passed = notesMatch,
            Detail = $"{writtenNotes.Count} of {plan.Notes.Count} notes found in the saved file"
        });

        if (plan.WidthMm <= 0 || plan.HeightMm <= 0)
        {
            result.Warnings.Add("The drawing has no width or no height, so only one overall dimension was added.");
        }

        if (plan.Notes.Count == 0)
        {
            result.Warnings.Add("No notes were entered, so none were added.");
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
            OutputFileName = (string.IsNullOrWhiteSpace(stem) ? "drawing" : stem) + "-dimensioned.dxf",
            OutputBytes = bytes
        };
    }

    private static bool Plan(OperationContext context, out DimensionPlan plan, out string? error)
    {
        plan = default;
        error = null;

        var document = context.Document;
        if (document is null)
        {
            error = "The drawing could not be read.";
            return false;
        }

        if (document.Layers.Contains(DimensionLayerName) || document.Layers.Contains(NotesLayerName))
        {
            error = $"The drawing already has a {DimensionLayerName} or {NotesLayerName} layer.";
            return false;
        }

        var notes = new List<string>();
        var text = context.Request.GetString(OperationParameterKeys.Notes);
        if (text is not null)
        {
            foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var note = line.Trim();
                if (note.Length == 0)
                {
                    continue;
                }

                if (note.Length > MaxNoteLength)
                {
                    error = $"Each note is limited to {MaxNoteLength} characters.";
                    return false;
                }

                if (note.Any(char.IsControl))
                {
                    error = "Notes cannot contain control characters.";
                    return false;
                }

                notes.Add(note);
            }

            if (notes.Count > MaxNoteLines)
            {
                error = $"Notes are limited to {MaxNoteLines} lines.";
                return false;
            }
        }

        var geometry = document.Entities.Where(e => e is not TextEntity).ToList();
        var box = Measure(geometry);
        var tolerance = document.Tolerance.Distance;
        var width = box.Width > tolerance ? box.Width : 0;
        var height = box.Height > tolerance ? box.Height : 0;

        if (width <= 0 && height <= 0)
        {
            error = "The drawing has no extents to dimension.";
            return false;
        }

        var textHeight = Math.Clamp(Math.Max(width, height) / 60.0, 2.5, 25.0);

        plan = new DimensionPlan(
            box.MinX,
            box.MinY,
            box.MaxX,
            box.MaxY,
            width,
            height,
            textHeight,
            textHeight * 4,
            notes);
        return true;
    }

    private static bool IsAdded(CadEntity entity) =>
        string.Equals(entity.Layer, DimensionLayerName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(entity.Layer, NotesLayerName, StringComparison.OrdinalIgnoreCase);

    private static bool Near(double first, double second, double tolerance) =>
        Math.Abs(first - second) <= Math.Max(tolerance, 1e-6 * Math.Max(Math.Abs(first), Math.Abs(second)));

    private static Dictionary<string, int> CountByType(IEnumerable<CadEntity> entities)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            var name = entity.GetType().Name;
            counts[name] = counts.TryGetValue(name, out var n) ? n + 1 : 1;
        }

        return counts;
    }

    private static Box Measure(IEnumerable<CadEntity> entities)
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

        foreach (var entity in entities)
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

        return maxX >= minX ? new Box(minX, minY, maxX, maxY) : new Box(0, 0, 0, 0);
    }

    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private readonly record struct Box(double MinX, double MinY, double MaxX, double MaxY)
    {
        public double Width => MaxX - MinX;

        public double Height => MaxY - MinY;
    }

    private readonly record struct DimensionPlan(
        double MinX,
        double MinY,
        double MaxX,
        double MaxY,
        double WidthMm,
        double HeightMm,
        double TextHeightMm,
        double OffsetMm,
        IReadOnlyList<string> Notes);
}
