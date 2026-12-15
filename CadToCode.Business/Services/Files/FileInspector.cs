using System.Text;
using CadToCode.Business.Interfaces;
using CadToCode.Database.Enums;
using CadToCode.Models.Options;
using IxMilia.Dxf;
using Microsoft.Extensions.Options;
using SixLabors.ImageSharp;

namespace CadToCode.Business.Services.Files;

public sealed class FileInspector : IFileInspector
{
    private const long MaxImagePixels = 40_000_000;

    private readonly IDxfCompatibilityService _compatibility;
    private readonly ConverterOptions _converter;

    public FileInspector(IDxfCompatibilityService compatibility, IOptions<ConverterOptions> converter)
    {
        _compatibility = compatibility;
        _converter = converter.Value;
    }

    public async Task<FileInspectionResult> InspectAsync(Stream fileStream, string originalFileName, CancellationToken cancellationToken = default)
    {
        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            await fileStream.CopyToAsync(buffer, cancellationToken);
            bytes = buffer.ToArray();
        }

        if (bytes.Length == 0)
        {
            return Rejected("The file is empty.");
        }

        var kind = DetectKind(bytes);
        if (kind == FileKind.Unknown)
        {
            return Rejected("The file content is not a DXF, DWG, PDF, PNG or JPG.");
        }

        var warnings = new List<string>();
        var extension = Path.GetExtension(originalFileName).ToLowerInvariant();
        if (!MatchesExtension(kind, extension))
        {
            warnings.Add($"The extension '{extension}' does not match the file content.");
        }

        return kind switch
        {
            FileKind.Dxf => await InspectDxfAsync(bytes, warnings, cancellationToken),
            FileKind.Dwg => InspectDwg(warnings),
            FileKind.Image => InspectImage(bytes, warnings),
            _ => new FileInspectionResult
            {
                IsSupported = true,
                Kind = FileKind.Pdf,
                TrustLevel = TrustLevel.Unverified,
                TypeLabel = "PDF document",
                Warnings = warnings
            }
        };
    }

    private static FileKind DetectKind(byte[] bytes)
    {
        if (StartsWith(bytes, "%PDF-"u8))
        {
            return FileKind.Pdf;
        }

        if (StartsWith(bytes, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })
            || StartsWith(bytes, new byte[] { 0xFF, 0xD8, 0xFF }))
        {
            return FileKind.Image;
        }

        if (StartsWith(bytes, "AutoCAD Binary DXF"u8))
        {
            return FileKind.Dxf;
        }

        if (StartsWith(bytes, "AC10"u8))
        {
            return FileKind.Dwg;
        }

        return LooksLikeTextDxf(bytes) ? FileKind.Dxf : FileKind.Unknown;
    }

    private static bool LooksLikeTextDxf(byte[] bytes)
    {
        var head = Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 16384));
        if (head.StartsWith("ï»¿", StringComparison.Ordinal))
        {
            head = head[3..];
        }

        var lines = head.Split('\n');
        for (var i = 0; i + 1 < lines.Length; i += 2)
        {
            var code = lines[i].Trim();
            if (code == "999")
            {
                continue;
            }

            return code == "0" && lines[i + 1].Trim() == "SECTION";
        }

        return false;
    }

    private async Task<FileInspectionResult> InspectDxfAsync(byte[] bytes, List<string> warnings, CancellationToken cancellationToken)
    {
        try
        {
            using var prepared = await _compatibility.PrepareAsync(new MemoryStream(bytes, writable: false), cancellationToken);
            prepared.Stream.Position = 0;
            var file = DxfFile.Load(prepared.Stream);

            var unit = MapUnit(file.Header.DefaultDrawingUnits);
            if (unit is null)
            {
                warnings.Add("The drawing does not declare a supported unit. Choose the unit.");
            }

            var width = Extent(file.Header.MinimumDrawingExtents.X, file.Header.MaximumDrawingExtents.X);
            var height = Extent(file.Header.MinimumDrawingExtents.Y, file.Header.MaximumDrawingExtents.Y);
            AddSizeWarning(unit, width, height, warnings);

            return new FileInspectionResult
            {
                IsSupported = true,
                Kind = FileKind.Dxf,
                TrustLevel = TrustLevel.Verified,
                TypeLabel = "2D drawing (DXF)",
                EntityCount = file.Entities.Count,
                LayerCount = file.Layers.Count,
                Width = width,
                Height = height,
                DetectedUnit = unit,
                Warnings = warnings
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Rejected("The DXF file could not be read.");
        }
    }

    private FileInspectionResult InspectDwg(List<string> warnings)
    {
        if (!_converter.IsDwgConfigured)
        {
            return Rejected("DWG is a closed format and no converter is configured. Export the drawing as DXF.");
        }

        return new FileInspectionResult
        {
            IsSupported = true,
            Kind = FileKind.Dwg,
            TrustLevel = TrustLevel.Verified,
            TypeLabel = "2D drawing (DWG)",
            Warnings = warnings
        };
    }

    private static FileInspectionResult InspectImage(byte[] bytes, List<string> warnings)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var info = Image.Identify(stream);

            if ((long)info.Width * info.Height > MaxImagePixels)
            {
                return Rejected("The image is too large.");
            }

            warnings.Add("Results from an image are unverified. Enter 2 known dimensions in mm.");

            return new FileInspectionResult
            {
                IsSupported = true,
                Kind = FileKind.Image,
                TrustLevel = TrustLevel.Unverified,
                TypeLabel = "Image",
                Width = info.Width,
                Height = info.Height,
                Warnings = warnings
            };
        }
        catch (Exception ex) when (ex is UnknownImageFormatException or InvalidImageContentException)
        {
            return Rejected("The image could not be read.");
        }
    }

    private static bool MatchesExtension(FileKind kind, string extension) => kind switch
    {
        FileKind.Dxf => extension == ".dxf",
        FileKind.Dwg => extension == ".dwg",
        FileKind.Pdf => extension == ".pdf",
        FileKind.Image => extension is ".png" or ".jpg" or ".jpeg",
        _ => false
    };

    private static string? MapUnit(DxfUnits units) => units switch
    {
        DxfUnits.Millimeters => "Millimeter",
        DxfUnits.Centimeters => "Centimeter",
        DxfUnits.Meters => "Meter",
        DxfUnits.Inches => "Inch",
        DxfUnits.Feet => "Foot",
        _ => null
    };

    private static double? Extent(double min, double max)
    {
        var size = max - min;
        return double.IsFinite(size) && size > 0 && size < 1e19 ? size : null;
    }

    private static void AddSizeWarning(string? unit, double? width, double? height, List<string> warnings)
    {
        if (unit is null || width is null || height is null)
        {
            return;
        }

        var toMm = unit switch
        {
            "Centimeter" => 10.0,
            "Meter" => 1000.0,
            "Inch" => 25.4,
            "Foot" => 304.8,
            _ => 1.0
        };

        var largestMm = Math.Max(width.Value, height.Value) * toMm;
        if (largestMm < 1 || largestMm > 100_000)
        {
            warnings.Add($"The unit '{unit}' does not fit the drawing size. Check it before confirming.");
        }
    }

    private static bool StartsWith(byte[] bytes, ReadOnlySpan<byte> prefix) =>
        bytes.AsSpan().StartsWith(prefix);

    private static FileInspectionResult Rejected(string message) =>
        new() { IsSupported = false, ErrorMessage = message };
}
