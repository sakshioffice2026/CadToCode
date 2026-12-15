using System.Globalization;
using CadToCode.Business.Geometry;
using CadToCode.Business.Interfaces;
using CadToCode.Database.Enums;
using CadToCode.Models.Constants;
using CadToCode.Models.Dtos;
using netDxf;
using DxfLayer = netDxf.Tables.Layer;
using DxfPolyline2D = netDxf.Entities.Polyline2D;
using DxfText = netDxf.Entities.Text;

namespace CadToCode.Business.Operations;

/// <summary>
/// Adds a sheet frame and title block around a DXF without moving or scaling the drawing.
/// The drawing must fit the chosen sheet at 1:1, otherwise the run is refused.
/// </summary>
public sealed class TitleBlockOperation : IOperation
{
    private const string LayerName = "TITLEBLOCK";

    private const int MaxTitleLength = 50;
    private const int MaxPartNumberLength = 16;
    private const int MaxRevisionLength = 4;

    private const double BindingMarginMm = 20;
    private const double MarginMm = 10;
    private const double GapMm = 5;
    private const double BlockWidthMm = 180;
    private const double BlockHeightMm = 40;
    private const double LabelHeightMm = 2.5;
    private const double ValueHeightMm = 4;

    private static readonly IReadOnlyDictionary<string, (double Width, double Height)> Sheets =
        new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase)
        {
            [SheetSizes.A3] = (420, 297),
            [SheetSizes.A2] = (594, 420),
            [SheetSizes.A1] = (841, 594)
        };

    private readonly IFileStorageService _storage;
    private readonly IDxfCompatibilityService _compatibility;
    private readonly DxfDocumentReader _reader;

    public TitleBlockOperation(
        IFileStorageService storage,
        IDxfCompatibilityService compatibility,
        DxfDocumentReader reader)
    {
        _storage = storage;
        _compatibility = compatibility;
        _reader = reader;
    }

    public string Key => OperationKeys.TitleBlock;

    public string DisplayName => "Title block";

    public IReadOnlyCollection<FileKind> SupportedKinds { get; } = new[] { FileKind.Dxf };

    public IReadOnlyList<OperationInputSpec> GetInputs(FileKind kind) => new[]
    {
        new OperationInputSpec
        {
            Key = OperationParameterKeys.Title,
            Label = "Title",
            Type = OperationInputType.Text,
            Required = true,
            Hint = $"Up to {MaxTitleLength} characters."
        },
        new OperationInputSpec
        {
            Key = OperationParameterKeys.PartNumber,
            Label = "Part number",
            Type = OperationInputType.Text,
            Required = true,
            Hint = $"Up to {MaxPartNumberLength} characters."
        },
        new OperationInputSpec
        {
            Key = OperationParameterKeys.Revision,
            Label = "Revision",
            Type = OperationInputType.Text,
            Required = true,
            Hint = $"Up to {MaxRevisionLength} characters."
        },
        new OperationInputSpec
        {
            Key = OperationParameterKeys.Sheet,
            Label = "Sheet size",
            Type = OperationInputType.Choice,
            Required = true,
            Choices = SheetSizes.All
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

        if (document.Layers.Contains(LayerName))
        {
            return OperationOutcome.Failed($"The drawing already has a {LayerName} layer.");
        }

        var mmPerUnit = context.MillimetersPerUnit;
        var layer = new DxfLayer(LayerName);

        Vector2 P(double x, double y) =>
            new((plan.OriginX + x) / mmPerUnit, (plan.OriginY + y) / mmPerUnit);

        void Rect(double x0, double y0, double x1, double y1)
        {
            var polyline = new DxfPolyline2D(new List<Vector2> { P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1) }, true)
            {
                Layer = layer
            };
            document.Entities.Add(polyline);
        }

        void Segment(double x0, double y0, double x1, double y1)
        {
            document.Entities.Add(new netDxf.Entities.Line(P(x0, y0), P(x1, y1)) { Layer = layer });
        }

        void Label(string text, double x, double y, double height)
        {
            document.Entities.Add(new DxfText(text, P(x, y), height / mmPerUnit) { Layer = layer });
        }

        var sheetW = plan.SheetWidth;
        var sheetH = plan.SheetHeight;
        var blockLeft = sheetW - MarginMm - BlockWidthMm;
        var blockBottom = MarginMm;
        var rowHeight = BlockHeightMm / 2;

        Rect(0, 0, sheetW, sheetH);
        Rect(BindingMarginMm, MarginMm, sheetW - MarginMm, sheetH - MarginMm);
        Rect(blockLeft, blockBottom, blockLeft + BlockWidthMm, blockBottom + BlockHeightMm);
        Segment(blockLeft, blockBottom + rowHeight, blockLeft + BlockWidthMm, blockBottom + rowHeight);

        var cells = new (string Label, string Value, double Width)[]
        {
            ("PART NO.", plan.PartNumber, 60),
            ("REV", plan.Revision, 20),
            ("SHEET", plan.Sheet, 25),
            ("UNITS", context.File.ConfirmedUnit ?? string.Empty, 40),
            ("SCALE", "1:1", 35)
        };

        var x = blockLeft;
        for (var i = 0; i < cells.Length; i++)
        {
            if (i > 0)
            {
                Segment(x, blockBottom, x, blockBottom + rowHeight);
            }

            Label(cells[i].Label, x + 1.5, blockBottom + rowHeight - 4, LabelHeightMm);
            Label(cells[i].Value, x + 1.5, blockBottom + 4, ValueHeightMm);
            x += cells[i].Width;
        }

        Label("TITLE", blockLeft + 1.5, blockBottom + BlockHeightMm - 4, LabelHeightMm);
        Label(plan.Title, blockLeft + 1.5, blockBottom + rowHeight + 4, ValueHeightMm);

        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            document.Save(buffer);
            bytes = buffer.ToArray();
        }

        CadDocument after;
        try
        {
            using var readBack = new MemoryStream(bytes);
            after = await _reader.ReadAsync(readBack, mmPerUnit, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            return OperationOutcome.Failed("The new file could not be read back, so it was not saved.");
        }

        var frameEntities = after.Entities.Where(e => IsTitleBlock(e)).ToList();
        var drawingEntities = after.Entities.Where(e => !IsTitleBlock(e)).ToList();

        var tolerance = before.Tolerance.Distance;
        var beforeBox = Measure(before.Entities);
        var drawingBox = Measure(drawingEntities);
        var frameBox = Measure(frameEntities);

        var beforeCounts = CountByType(before.Entities);
        var drawingCounts = CountByType(drawingEntities);
        var unchanged = beforeCounts.Count == drawingCounts.Count
                        && beforeCounts.All(p => drawingCounts.TryGetValue(p.Key, out var n) && n == p.Value)
                        && Near(beforeBox.MinX, drawingBox.MinX, tolerance)
                        && Near(beforeBox.MinY, drawingBox.MinY, tolerance)
                        && Near(beforeBox.MaxX, drawingBox.MaxX, tolerance)
                        && Near(beforeBox.MaxY, drawingBox.MaxY, tolerance);

        var frameSizeOk = Near(frameBox.Width, sheetW, tolerance) && Near(frameBox.Height, sheetH, tolerance);

        var innerLeft = frameBox.MinX + BindingMarginMm;
        var innerRight = frameBox.MinX + sheetW - MarginMm;
        var innerBottom = frameBox.MinY + MarginMm + BlockHeightMm + GapMm;
        var innerTop = frameBox.MinY + sheetH - MarginMm;
        var insideFrame = drawingBox.MinX >= innerLeft - tolerance
                          && drawingBox.MaxX <= innerRight + tolerance
                          && drawingBox.MinY >= innerBottom - tolerance
                          && drawingBox.MaxY <= innerTop + tolerance;

        var written = frameEntities.OfType<TextEntity>().Select(t => t.Value).ToHashSet(StringComparer.Ordinal);
        var fieldsOk = written.Contains(plan.Title)
                       && written.Contains(plan.PartNumber)
                       && written.Contains(plan.Revision)
                       && written.Contains(plan.Sheet);

        var result = new OperationResultDto
        {
            Success = true,
            Operation = DisplayName,
            FileId = context.File.Id,
            Columns = new List<string> { "Field", "Value" },
            Warnings = before.Warnings.ToList()
        };

        result.Rows.Add(new List<string> { "Title", plan.Title });
        result.Rows.Add(new List<string> { "Part number", plan.PartNumber });
        result.Rows.Add(new List<string> { "Revision", plan.Revision });
        result.Rows.Add(new List<string> { "Sheet", $"{plan.Sheet} ({Format(sheetW)} x {Format(sheetH)} mm)" });
        result.Rows.Add(new List<string> { "Scale", "1:1 (drawing is not scaled)" });
        result.Rows.Add(new List<string> { "Unit", context.File.ConfirmedUnit ?? string.Empty });
        result.Rows.Add(new List<string> { "Drawing size (mm)", $"{Format(drawingBox.Width)} x {Format(drawingBox.Height)}" });
        result.Rows.Add(new List<string> { "Layer", LayerName });

        result.Checks.Add(new OperationCheckDto
        {
            Name = "Original geometry unchanged",
            Passed = unchanged,
            Detail = unchanged ? "Same entities and extents as the source" : "Entities or extents differ from the source"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Drawing inside the frame at 1:1",
            Passed = insideFrame,
            Detail = $"Drawing {Format(drawingBox.Width)} x {Format(drawingBox.Height)} mm, free area {Format(plan.AvailableWidth)} x {Format(plan.AvailableHeight)} mm"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Sheet size correct",
            Passed = frameSizeOk,
            Detail = $"Frame {Format(frameBox.Width)} x {Format(frameBox.Height)} mm, expected {Format(sheetW)} x {Format(sheetH)} mm"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Title block fields written",
            Passed = fieldsOk,
            Detail = fieldsOk ? "Title, part number, revision and sheet found in the saved file" : "A field is missing from the saved file"
        });

        result.IsVerified = context.File.Kind == FileKind.Dxf && result.Checks.All(c => c.Passed);

        if (!result.IsVerified)
        {
            result.Warnings.Add("At least one check failed. Do not use this output without reviewing it.");
        }

        var stem = Path.GetFileNameWithoutExtension(context.File.OriginalFileName);
        return new OperationOutcome
        {
            Result = result,
            OutputFileName = (string.IsNullOrWhiteSpace(stem) ? "drawing" : stem) + "-titleblock.dxf",
            OutputBytes = bytes
        };
    }

    private static bool Plan(OperationContext context, out SheetPlan plan, out string? error)
    {
        plan = default;
        error = null;

        var document = context.Document;
        var title = context.Request.GetString(OperationParameterKeys.Title);
        var part = context.Request.GetString(OperationParameterKeys.PartNumber);
        var revision = context.Request.GetString(OperationParameterKeys.Revision);
        var sheet = context.Request.GetString(OperationParameterKeys.Sheet);

        if (document is null || title is null || part is null || revision is null || sheet is null)
        {
            error = "Title, part number, revision and sheet size are required.";
            return false;
        }

        if (!Sheets.TryGetValue(sheet, out var size))
        {
            error = $"Sheet size must be one of: {string.Join(", ", SheetSizes.All)}.";
            return false;
        }

        if (title.Length > MaxTitleLength || part.Length > MaxPartNumberLength || revision.Length > MaxRevisionLength)
        {
            error = $"Title is limited to {MaxTitleLength}, part number to {MaxPartNumberLength} and revision to {MaxRevisionLength} characters.";
            return false;
        }

        if (title.Any(char.IsControl) || part.Any(char.IsControl) || revision.Any(char.IsControl))
        {
            error = "Text fields cannot contain control characters.";
            return false;
        }

        if (document.Layers.Contains(LayerName))
        {
            error = $"The drawing already has a {LayerName} layer.";
            return false;
        }

        var box = Measure(document.Entities);
        if (box.Width <= 0 && box.Height <= 0)
        {
            error = "The drawing has no geometry to place on a sheet.";
            return false;
        }

        var innerLeft = BindingMarginMm;
        var innerRight = size.Width - MarginMm;
        var innerBottom = MarginMm + BlockHeightMm + GapMm;
        var innerTop = size.Height - MarginMm;
        var availableWidth = innerRight - innerLeft;
        var availableHeight = innerTop - innerBottom;

        if (box.Width > availableWidth || box.Height > availableHeight)
        {
            error = $"The drawing ({Format(box.Width)} x {Format(box.Height)} mm) does not fit {sheet.ToUpperInvariant()} at 1:1 "
                    + $"(free area {Format(availableWidth)} x {Format(availableHeight)} mm). Choose a larger sheet or scale the drawing first.";
            return false;
        }

        var targetMinX = innerLeft + (availableWidth - box.Width) / 2;
        var targetMinY = innerBottom + (availableHeight - box.Height) / 2;

        plan = new SheetPlan(
            sheet.ToUpperInvariant(),
            title,
            part,
            revision,
            size.Width,
            size.Height,
            availableWidth,
            availableHeight,
            box.MinX - targetMinX,
            box.MinY - targetMinY);
        return true;
    }

    private static bool IsTitleBlock(CadEntity entity) =>
        string.Equals(entity.Layer, LayerName, StringComparison.OrdinalIgnoreCase);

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

    private readonly record struct SheetPlan(
        string Sheet,
        string Title,
        string PartNumber,
        string Revision,
        double SheetWidth,
        double SheetHeight,
        double AvailableWidth,
        double AvailableHeight,
        double OriginX,
        double OriginY);
}
