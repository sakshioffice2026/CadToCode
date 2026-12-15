using System.Diagnostics;
using System.Text.RegularExpressions;
using CadToCode.Business.Interfaces;
using CadToCode.Database.Enums;
using CadToCode.Models.Enums;
using CadToCode.Models.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CadToCode.Business.Conversion;

public sealed record DwgEngineResult(bool Success, string? Error, byte[]? Bytes)
{
    public static DwgEngineResult Failed(string error) => new(false, error, null);
}

/// <summary>Runs the external DWG converter. Other converters use it to read DWG files through DXF.</summary>
public interface IDwgEngine
{
    bool IsConfigured { get; }

    Task<DwgEngineResult> DwgToDxfAsync(Stream dwg, string outputVersion, CancellationToken cancellationToken = default);

    Task<DwgEngineResult> DxfToDwgAsync(Stream dxf, string outputVersion, CancellationToken cancellationToken = default);
}

/// <summary>
/// Drives the ODA File Converter command line: input folder, output folder, output version,
/// output type, recurse flag, audit flag and input filter. The tool works on folders, so each call uses its own temporary folders.
/// </summary>
public sealed class OdaDwgEngine : IDwgEngine
{
    private const long MaxOutputBytes = 200L * 1024 * 1024;

    // The converter is not safe to run twice at the same time.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly ConverterOptions _options;
    private readonly ILogger<OdaDwgEngine> _logger;

    public OdaDwgEngine(IOptions<ConverterOptions> options, ILogger<OdaDwgEngine> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public bool IsConfigured => _options.IsDwgConfigured;

    public Task<DwgEngineResult> DwgToDxfAsync(Stream dwg, string outputVersion, CancellationToken cancellationToken = default) =>
        RunAsync(dwg, ".dwg", "*.DWG", outputVersion, "DXF", ".dxf", cancellationToken);

    public Task<DwgEngineResult> DxfToDwgAsync(Stream dxf, string outputVersion, CancellationToken cancellationToken = default) =>
        RunAsync(dxf, ".dxf", "*.DXF", outputVersion, "DWG", ".dwg", cancellationToken);

    private async Task<DwgEngineResult> RunAsync(
        Stream input,
        string inputExtension,
        string inputFilter,
        string outputVersion,
        string outputType,
        string outputExtension,
        CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            return DwgEngineResult.Failed("No DWG converter is configured.");
        }

        var root = Path.Combine(Path.GetTempPath(), "linework-dwg-" + Guid.NewGuid().ToString("N"));
        var inputDirectory = Path.Combine(root, "in");
        var outputDirectory = Path.Combine(root, "out");

        await Gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(inputDirectory);
            Directory.CreateDirectory(outputDirectory);

            // The file name is fixed. Nothing from the upload reaches the command line or the file system.
            var inputPath = Path.Combine(inputDirectory, "input" + inputExtension);
            await using (var target = new FileStream(inputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                await input.CopyToAsync(target, cancellationToken);
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = _options.DwgConverterPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            startInfo.ArgumentList.Add(inputDirectory);
            startInfo.ArgumentList.Add(outputDirectory);
            startInfo.ArgumentList.Add(outputVersion);
            startInfo.ArgumentList.Add(outputType);
            startInfo.ArgumentList.Add("0");
            startInfo.ArgumentList.Add("1");
            startInfo.ArgumentList.Add(inputFilter);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, _options.TimeoutSeconds)));

            using var process = new Process { StartInfo = startInfo };

            try
            {
                process.Start();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _logger.LogError(ex, "The DWG converter could not be started.");
                return DwgEngineResult.Failed("The DWG converter could not be started.");
            }

            // The output is read so the process cannot block on a full pipe. It is not shown to the user.
            var standardOutput = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var standardError = process.StandardError.ReadToEndAsync(CancellationToken.None);

            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                KillQuietly(process);

                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                return DwgEngineResult.Failed("The DWG converter took too long and was stopped.");
            }

            await Task.WhenAll(standardOutput, standardError);

            if (process.ExitCode != 0)
            {
                _logger.LogWarning("The DWG converter exited with code {Code}.", process.ExitCode);
                return DwgEngineResult.Failed("The DWG converter could not convert this file.");
            }

            var outputPath = Path.Combine(outputDirectory, "input" + outputExtension);
            if (!File.Exists(outputPath))
            {
                return DwgEngineResult.Failed("The DWG converter did not produce a file. The input may be damaged.");
            }

            var info = new FileInfo(outputPath);
            if (info.Length == 0)
            {
                return DwgEngineResult.Failed("The DWG converter produced an empty file.");
            }

            if (info.Length > MaxOutputBytes)
            {
                return DwgEngineResult.Failed("The converted file is too large.");
            }

            return new DwgEngineResult(true, null, await File.ReadAllBytesAsync(outputPath, cancellationToken));
        }
        finally
        {
            Gate.Release();

            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (IOException)
            {
                // The temporary folder is left for the operating system to clean up.
            }
            catch (UnauthorizedAccessException)
            {
                // Same as above.
            }
        }
    }

    private static void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // The process ended between the check and the kill.
        }
    }
}

/// <summary>DWG to DXF and DXF to DWG. A closed DWG is refused when no converter is configured.</summary>
public sealed class DwgDxfConverter : IFormatConverter
{
    private const string DwgOutputVersion = "ACAD2018";

    private readonly IFileStorageService _storage;
    private readonly IDwgEngine _engine;

    public DwgDxfConverter(IFileStorageService storage, IDwgEngine engine)
    {
        _storage = storage;
        _engine = engine;
    }

    public string Key => "dwg-dxf";

    public bool CanConvert(FileKind source, TargetFormat target) =>
        (source == FileKind.Dwg && target.IsDxf())
        || (source == FileKind.Dxf && target == TargetFormat.Dwg);

    public string? Validate(ConversionContext context) =>
        _engine.IsConfigured
            ? null
            : "DWG is a closed format and no DWG converter is configured. Ask an administrator to set ConverterOptions:DwgConverterPath, or export the drawing as DXF.";

    public async Task<ConversionOutput> ConvertAsync(ConversionContext context, CancellationToken cancellationToken = default)
    {
        if (!_engine.IsConfigured)
        {
            return ConversionOutput.Failed(Validate(context)!);
        }

        var stream = await _storage.OpenReadAsync(context.File.StoredFilePath, cancellationToken);
        if (stream is null)
        {
            return ConversionOutput.Failed("The stored file could not be found.");
        }

        var baseName = SafeBaseName(context.File.OriginalFileName);
        DwgEngineResult engineResult;
        string outputName;

        await using (stream)
        {
            if (context.File.Kind == FileKind.Dwg)
            {
                if (!TryGetDxfVersion(context.Target, out var version, out var label))
                {
                    return ConversionOutput.Failed("The target DXF version is not supported.");
                }

                engineResult = await _engine.DwgToDxfAsync(stream, version, cancellationToken);
                outputName = $"{baseName}_{label}.dxf";
            }
            else
            {
                engineResult = await _engine.DxfToDwgAsync(stream, DwgOutputVersion, cancellationToken);
                outputName = $"{baseName}.dwg";
            }
        }

        if (!engineResult.Success || engineResult.Bytes is null)
        {
            return ConversionOutput.Failed(engineResult.Error ?? "The DWG converter could not convert this file.");
        }

        return new ConversionOutput
        {
            Success = true,
            OutputFileName = outputName,
            OutputBytes = engineResult.Bytes,
            IsVerified = context.File.TrustLevel == TrustLevel.Verified,
            Warnings = new[] { "The file was converted by the external DWG converter. Check the fidelity report before relying on it." }
        };
    }

    private static bool TryGetDxfVersion(TargetFormat target, out string version, out string label)
    {
        switch (target)
        {
            case TargetFormat.DxfR12:
                version = "ACAD12";
                label = "R12";
                return true;
            case TargetFormat.DxfR2000:
                version = "ACAD2000";
                label = "R2000";
                return true;
            case TargetFormat.DxfR2007:
                version = "ACAD2007";
                label = "R2007";
                return true;
            case TargetFormat.DxfR2010:
                version = "ACAD2010";
                label = "R2010";
                return true;
            case TargetFormat.DxfR2018:
                version = "ACAD2018";
                label = "R2018";
                return true;
            default:
                version = string.Empty;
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
