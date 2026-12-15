using System.Text.RegularExpressions;
using CadToCode.Business.Interfaces;
using CadToCode.Database.Enums;
using CadToCode.Models.Enums;
using netDxf;

namespace CadToCode.Business.Conversion;

/// <summary>Writes a DXF again at another DXF version. Geometry is not changed.</summary>
public sealed class DxfVersionConverter : IFormatConverter
{
    private readonly IFileStorageService _storage;
    private readonly IDxfCompatibilityService _compatibility;

    public DxfVersionConverter(IFileStorageService storage, IDxfCompatibilityService compatibility)
    {
        _storage = storage;
        _compatibility = compatibility;
    }

    public string Key => "dxf-version";

    public bool CanConvert(FileKind source, TargetFormat target) =>
        source == FileKind.Dxf && target.IsDxf();

    public string? Validate(ConversionContext context) =>
        context.File.Kind == FileKind.Dxf && context.Target.IsDxf()
            ? null
            : "This converter only writes DXF files from DXF files.";

    public async Task<ConversionOutput> ConvertAsync(ConversionContext context, CancellationToken cancellationToken = default)
    {
        if (!TryGetVersion(context.Target, out var version, out var label))
        {
            return ConversionOutput.Failed("The target DXF version is not supported.");
        }

        var stream = await _storage.OpenReadAsync(context.File.StoredFilePath, cancellationToken);
        if (stream is null)
        {
            return ConversionOutput.Failed("The stored file could not be found.");
        }

        var warnings = new List<string>();
        DxfDocument? document;

        await using (stream)
        {
            using var prepared = await _compatibility.PrepareAsync(stream, cancellationToken);
            if (prepared.IsDwg)
            {
                return ConversionOutput.Failed("DWG is a closed format. Convert the file to DXF first.");
            }

            warnings.AddRange(prepared.Notes);
            prepared.Stream.Position = 0;

            try
            {
                document = await Task.Run(() => DxfDocument.Load(prepared.Stream), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return ConversionOutput.Failed("The DXF file could not be read.");
            }
        }

        if (document is null)
        {
            return ConversionOutput.Failed("The DXF file could not be read.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        byte[] bytes;
        try
        {
            if (!DxfVersionMapping.TryToNetDxf(version, out var netVersion))
            {
                return ConversionOutput.Failed(
                    "This DXF version is not supported by netDxf.");
            }

            document.DrawingVariables.AcadVer = netVersion;

            using var buffer = new MemoryStream();
            if (!document.Save(buffer))
            {
                return ConversionOutput.Failed($"The file could not be written as {context.Target.Label()}.");
            }

            bytes = buffer.ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ConversionOutput.Failed($"The file could not be written as {context.Target.Label()}.");
        }

        if (bytes.Length == 0)
        {
            return ConversionOutput.Failed($"The file could not be written as {context.Target.Label()}.");
        }

        if (version < DxfVersion.AutoCad2010)
        {
            warnings.Add($"{label} cannot store every feature of newer files. Check the fidelity report for dropped or approximated entities.");
        }

        return new ConversionOutput
        {
            Success = true,
            OutputFileName = $"{SafeBaseName(context.File.OriginalFileName)}_{label}{context.Target.Extension()}",
            OutputBytes = bytes,
            IsVerified = context.File.Kind == FileKind.Dxf,
            Warnings = warnings
        };
    }

    private static bool TryGetVersion(TargetFormat target, out DxfVersion version, out string label)
    {
        switch (target)
        {
            case TargetFormat.DxfR12:
                version = DxfVersion.AutoCad12;
                label = "R12";
                return true;
            case TargetFormat.DxfR2000:
                version = DxfVersion.AutoCad2000;
                label = "R2000";
                return true;
            case TargetFormat.DxfR2007:
                version = DxfVersion.AutoCad2007;
                label = "R2007";
                return true;
            case TargetFormat.DxfR2010:
                version = DxfVersion.AutoCad2010;
                label = "R2010";
                return true;
            case TargetFormat.DxfR2018:
                version = DxfVersion.AutoCad2018;
                label = "R2018";
                return true;
            default:
                version = DxfVersion.Unknown;
                label = string.Empty;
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
