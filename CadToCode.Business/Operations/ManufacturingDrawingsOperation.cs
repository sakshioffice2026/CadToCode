using System.Globalization;
using CadToCode.Business.Interfaces;
using CadToCode.Database.Enums;
using CadToCode.Models.Constants;
using CadToCode.Models.Dtos;

namespace CadToCode.Business.Operations;

/// <summary>
/// Splits a general arrangement drawing into one drawing per part and returns the drawings as a zip.
/// Parts, flagged entities and unmatched dimensions are reported so the result can be checked before use.
/// </summary>
public sealed class ManufacturingDrawingsOperation : IOperation
{
    private readonly IFileStorageService _storage;
    private readonly IDxfCompatibilityService _compatibility;
    private readonly IManufacturingDrawingService _manufacturing;

    public ManufacturingDrawingsOperation(
        IFileStorageService storage,
        IDxfCompatibilityService compatibility,
        IManufacturingDrawingService manufacturing)
    {
        _storage = storage;
        _compatibility = compatibility;
        _manufacturing = manufacturing;
    }

    public string Key => OperationKeys.ManufacturingDrawings;

    public string DisplayName => "Manufacturing drawings";

    public IReadOnlyCollection<FileKind> SupportedKinds { get; } = new[] { FileKind.Dxf };

    public IReadOnlyList<OperationInputSpec> GetInputs(FileKind kind) => Array.Empty<OperationInputSpec>();

    public string? Validate(OperationContext context) =>
        context.HasGeometry ? null : "The drawing could not be read.";

    public async Task<OperationOutcome> ExecuteAsync(OperationContext context, CancellationToken cancellationToken = default)
    {
        if (!context.HasGeometry)
        {
            return OperationOutcome.Failed("The drawing could not be read.");
        }

        var stream = await _storage.OpenReadAsync(context.File.StoredFilePath, cancellationToken);
        if (stream is null)
        {
            return OperationOutcome.Failed("The stored file could not be found.");
        }

        var sourceName = Path.GetFileNameWithoutExtension(Path.GetFileName(context.File.OriginalFileName ?? string.Empty));
        if (sourceName.Length == 0)
        {
            sourceName = "general-arrangement";
        }

        var request = new CadAssistManufacturingRequest
        {
            IncludeAllParts = true,
            GaFileName = sourceName + ".dxf"
        };

        CadAssistManufacturingResult generated;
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
                generated = await _manufacturing.GenerateFromGaDxfAsync(
                    prepared.Stream, sourceName + ".dxf", request, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return OperationOutcome.Failed("The manufacturing drawings could not be generated.");
            }
        }

        if (!generated.Success)
        {
            return OperationOutcome.Failed(generated.Error ?? "No manufacturing drawings were generated.");
        }

        var zip = await _manufacturing.OpenZipAsync(generated.JobId, cancellationToken);
        if (zip is null)
        {
            return OperationOutcome.Failed("The generated drawings could not be packaged.");
        }

        byte[] bytes;
        string zipName;
        await using (var content = zip.Value.Content)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            bytes = buffer.ToArray();
            zipName = zip.Value.FileName;
        }

        var result = new OperationResultDto
        {
            Success = true,
            Operation = DisplayName,
            FileId = context.File.Id,
            IsVerified = generated.TotalFlagged == 0
                         && generated.TotalRemoved == 0
                         && generated.UnmatchedDimensions == 0,
            Columns = new List<string>
            {
                "Part", "Drawing no", "Entities", "Source entities", "Flagged", "Removed", "File"
            },
            Warnings = generated.Warnings.ToList()
        };

        foreach (var part in generated.Parts)
        {
            result.Rows.Add(new List<string>
            {
                part.Name,
                part.DrawingNumber,
                part.EntityCount.ToString(CultureInfo.InvariantCulture),
                part.SourceEntityCount.ToString(CultureInfo.InvariantCulture),
                part.FlaggedCount.ToString(CultureInfo.InvariantCulture),
                part.RemovedCount.ToString(CultureInfo.InvariantCulture),
                part.FileName
            });
        }

        result.Checks.Add(new OperationCheckDto
        {
            Name = "No flagged entities",
            Passed = generated.TotalFlagged == 0,
            Detail = $"{generated.TotalFlagged} entities flagged for review"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "No removed entities",
            Passed = generated.TotalRemoved == 0,
            Detail = $"{generated.TotalRemoved} entities removed"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Every dimension matched to a part",
            Passed = generated.UnmatchedDimensions == 0,
            Detail = $"{generated.UnmatchedDimensions} dimensions not matched"
        });

        if (generated.Skipped.Count > 0)
        {
            result.Warnings.Add($"Skipped: {string.Join(", ", generated.Skipped)}.");
        }

        if (generated.SkippedSmall.Count > 0)
        {
            result.Warnings.Add($"Skipped as too small: {string.Join(", ", generated.SkippedSmall)}.");
        }

        return new OperationOutcome
        {
            Result = result,
            OutputFileName = zipName,
            OutputBytes = bytes
        };
    }
}
