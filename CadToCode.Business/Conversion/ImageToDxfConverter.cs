using System.Globalization;
using Vector2 = netDxf.Vector2;
using System.Text.RegularExpressions;
using CadToCode.Business.Interfaces;
using CadToCode.Business.Services;
using CadToCode.Database.Enums;
using IxMilia.Dxf;
using CadToCode.Models.Enums;
using netDxf;
using netDxf.Tables;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using netDxf.Units;
namespace CadToCode.Business.Conversion;

/// <summary>
/// Traces lines, loops, circles and arcs from a raster image into a DXF. The scale is the confirmed
/// millimetres per pixel. The result is always Unverified and carries a scale-error statement.
/// </summary>
public sealed class ImageToDxfConverter : IFormatConverter
{
    public const string ScaleErrorKey = "scale-error-percent";

    private const int MaxWorkingDimension = 1200;
    private const long MaxPixels = 40_000_000;
    private const double MinSegmentPixels = 2.0;
    private const double MinRadiusPixels = 1.0;

    private const string EdgeLayer = "IMG_EDGE";
    private const string OutlineLayer = "IMG_OUTLINE";
    private const string CircleLayer = "IMG_CIRCLE";
    private const string ArcLayer = "IMG_ARC";

    private readonly IFileStorageService _storage;

    public ImageToDxfConverter(IFileStorageService storage)
    {
        _storage = storage;
    }

    public string Key => "image-to-dxf";

    public bool CanConvert(FileKind source, TargetFormat target) =>
        source == FileKind.Image && target.IsDxf();

    public string? Validate(ConversionContext context)
    {
        if (!CanConvert(context.File.Kind, context.Target))
        {
            return "This converter writes DXF files from images only.";
        }

        if (context.File.ScaleFactor is not > 0)
        {
            return "Enter 2 known dimensions in mm before converting an image.";
        }

        if (context.Parameters.TryGetValue(ScaleErrorKey, out var error) && !string.IsNullOrWhiteSpace(error)
            && (!double.TryParse(error.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
                || !double.IsFinite(percent) || percent < 0 || percent > 100))
        {
            return "The scale error must be a percentage from 0 to 100.";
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

        byte[] imageBytes;
        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            imageBytes = buffer.ToArray();
        }

        double? scaleError = null;
        if (context.Parameters.TryGetValue(ScaleErrorKey, out var errorText) && !string.IsNullOrWhiteSpace(errorText))
        {
            scaleError = double.Parse(errorText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        var mmPerPixel = (double)context.File.ScaleFactor!.Value;
        var baseName = SafeBaseName(context.File.OriginalFileName);

        try
        {
            return await Task.Run(
                () => Trace(imageBytes, mmPerPixel, scaleError, version, baseName, cancellationToken),
                cancellationToken);
        }
        catch (Exception ex) when (ex is UnknownImageFormatException or InvalidImageContentException or NotSupportedException)
        {
            return ConversionOutput.Failed("The image could not be read.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ConversionOutput.Failed("The image could not be traced.");
        }
    }

    private static ConversionOutput Trace(
        byte[] imageBytes,
        double mmPerPixel,
        double? scaleError,
        DxfVersion version,
        string baseName,
        CancellationToken cancellationToken)
    {
        ImageInfo info;
        using (var identify = new MemoryStream(imageBytes, writable: false))
        {
            info = Image.Identify(identify);
        }

        if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > MaxPixels)
        {
            return ConversionOutput.Failed("The image resolution is invalid or too large.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var image = Image.Load<Rgba32>(imageBytes);
        var originalWidth = image.Width;
        var originalHeight = image.Height;
        var workingWidth = originalWidth;
        var workingHeight = originalHeight;
        var longest = Math.Max(workingWidth, workingHeight);

        if (longest > MaxWorkingDimension)
        {
            var ratio = (double)MaxWorkingDimension / longest;
            workingWidth = Math.Max(1, (int)Math.Round(workingWidth * ratio));
            workingHeight = Math.Max(1, (int)Math.Round(workingHeight * ratio));
            image.Mutate(context => context.Resize(workingWidth, workingHeight));
        }

        // Millimetres per working pixel. Each working pixel covers 1/scale original pixels.
        var mmPerWorkingX = mmPerPixel * originalWidth / workingWidth;
        var mmPerWorkingY = mmPerPixel * originalHeight / workingHeight;
        var mmPerWorking = (mmPerWorkingX + mmPerWorkingY) / 2.0;

        var gray = ImageFeatureExtractor.ToGray(image);
        var features = ImageFeatureExtractor.Analyze(
            gray,
            workingWidth,
            workingHeight,
            Array.Empty<PixelRegion>(),
            cancellationToken);

        Vector2 ToMm(double px, double py) =>
            new(px * mmPerWorkingX, (workingHeight - py) * mmPerWorkingY);

        if (!DxfVersionMapping.TryToNetDxf(version, out var netVersion))
        {
            return ConversionOutput.Failed(
                "This DXF version is not supported by netDxf.");
        }

        var document = new netDxf.DxfDocument(netVersion);
        document.DrawingVariables.InsUnits = DrawingUnits.Millimeters;

        var edgeLayer = new Layer(EdgeLayer);
        var outlineLayer = new Layer(OutlineLayer);
        var circleLayer = new Layer(CircleLayer);
        var arcLayer = new Layer(ArcLayer);

        var lines = 0;
        var loops = 0;
        var circles = 0;
        var arcs = 0;

        foreach (var segment in features.Segments)
        {
            if (segment.Length < MinSegmentPixels)
            {
                continue;
            }

            var start = ToMm(segment.X1, segment.Y1);
            var end = ToMm(segment.X2, segment.Y2);
            if (!IsFinite(start) || !IsFinite(end))
            {
                continue;
            }

            document.Entities.Add(new netDxf.Entities.Line(start, end) { Layer = edgeLayer });
            lines++;
        }

        foreach (var loop in features.Loops)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (loop.Points.Count < 3)
            {
                continue;
            }

            var points = loop.Points.Select(p => ToMm(p.X, p.Y)).Where(IsFinite).ToList();
            if (points.Count < 3)
            {
                continue;
            }

            document.Entities.Add(new netDxf.Entities.Polyline2D(points, true) { Layer = outlineLayer });
            loops++;
        }

        foreach (var circle in features.Circles)
        {
            if (circle.Radius <= MinRadiusPixels)
            {
                continue;
            }

            var center = ToMm(circle.CenterX, circle.CenterY);
            var radius = circle.Radius * mmPerWorking;
            if (!IsFinite(center) || !double.IsFinite(radius) || radius <= 0)
            {
                continue;
            }

            document.Entities.Add(new netDxf.Entities.Circle(center, radius) { Layer = circleLayer });
            circles++;
        }

        foreach (var arc in features.Arcs)
        {
            if (arc.Radius <= MinRadiusPixels)
            {
                continue;
            }

            var center = ToMm(arc.CenterX, arc.CenterY);
            var radius = arc.Radius * mmPerWorking;
            if (!IsFinite(center) || !double.IsFinite(radius) || radius <= 0
                || !double.IsFinite(arc.StartDegrees) || !double.IsFinite(arc.EndDegrees))
            {
                continue;
            }

            // The extractor already reports angles counter-clockwise with Y pointing up.
            document.Entities.Add(new netDxf.Entities.Arc(center, radius, arc.StartDegrees, arc.EndDegrees) { Layer = arcLayer });
            arcs++;
        }

        if (lines + loops + circles + arcs == 0)
        {
            return ConversionOutput.Failed("No usable drawing geometry was detected in the image.");
        }

        var warnings = new List<string>
        {
            "Traced from an image. This result is Unverified and must be checked against the original before use.",
            $"Scale used: {mmPerPixel:0.######} mm per pixel. Features are located to about ±{mmPerWorking:0.###} mm (one working pixel).",
            "Text, dimensions and hatches in the image are not traced."
        };

        if (scaleError is { } percent)
        {
            warnings.Add($"Scale error from the known dimensions: ±{percent:0.##}%.");
        }
        else
        {
            warnings.Add("The scale error was not recorded for this file. Treat all lengths as approximate.");
        }

        warnings.AddRange(features.Notes.Where(n => !string.IsNullOrWhiteSpace(n)));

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
            ScaleErrorPercent = scaleError,
            Warnings = warnings
        };
    }

    private static bool IsFinite(Vector2 point) => double.IsFinite(point.X) && double.IsFinite(point.Y);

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

    private static string SafeBaseName(string? originalFileName)
    {
        var name = Regex.Replace(
            Path.GetFileNameWithoutExtension(Path.GetFileName(originalFileName ?? string.Empty)),
            @"[^A-Za-z0-9_.\- ]+",
            "_");

        return name.Length == 0 ? "converted" : name;
    }
}
