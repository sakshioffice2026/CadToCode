using System.Globalization;
using CadToCode.Business.Interfaces;
using CadToCode.Business.Services.Fabrication;
using CadToCode.Database.Enums;
using CadToCode.Models.Constants;
using CadToCode.Models.Dtos;

namespace CadToCode.Business.Operations;

/// <summary>
/// Reads a general arrangement drawing and lists the parts and sizes the fabrication reader recognises.
/// Nothing is written back to the drawing.
/// </summary>
public sealed class GeneralArrangementOperation : IOperation
{
    private readonly IFileStorageService _storage;
    private readonly IDxfCompatibilityService _compatibility;
    private readonly FabricationDrawingService _fabrication;

    public GeneralArrangementOperation(
        IFileStorageService storage,
        IDxfCompatibilityService compatibility,
        FabricationDrawingService fabrication)
    {
        _storage = storage;
        _compatibility = compatibility;
        _fabrication = fabrication;
    }

    public string Key => OperationKeys.GeneralArrangement;

    public string DisplayName => "General arrangement";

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

        var tempPath = Path.Combine(Path.GetTempPath(), $"linework-ga-{Guid.NewGuid():N}.dxf");

        try
        {
            await using (stream)
            {
                using var prepared = await _compatibility.PrepareAsync(stream, cancellationToken);
                if (prepared.IsDwg)
                {
                    return OperationOutcome.Failed("DWG is a closed format. Convert the file to DXF first.");
                }

                prepared.Stream.Position = 0;

                await using var target = new FileStream(
                    tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                await prepared.Stream.CopyToAsync(target, cancellationToken);
            }

            FabricationGaReadResult read;
            try
            {
                read = await Task.Run(
                    () => _fabrication.ReadGa(tempPath, context.File.Id, context.File.OriginalFileName),
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return OperationOutcome.Failed("The general arrangement could not be read.");
            }

            if (read.Parts.Count == 0)
            {
                return OperationOutcome.Failed("No parts were recognised in this general arrangement.");
            }

            var result = new OperationResultDto
            {
                Success = true,
                Operation = DisplayName,
                FileId = context.File.Id,
                IsVerified = read.Warnings.Count == 0 && read.Parts.All(p => p.Include),
                Columns = new List<string> { "Part", "Drawing code", "Drawing no", "Included", "Sizes" },
                Warnings = read.Warnings.ToList()
            };

            foreach (var part in read.Parts)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var sizes = string.Join(
                    "; ",
                    part.Sizes
                        .OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(s => $"{s.Key} = {s.Value.ToString("0.##", CultureInfo.InvariantCulture)}"));

                result.Rows.Add(new List<string>
                {
                    part.Name,
                    part.DrawingCode,
                    part.DrawingNo,
                    part.Include ? "Yes" : "No",
                    sizes
                });
            }

            result.Checks.Add(new OperationCheckDto
            {
                Name = "Job number found",
                Passed = read.JobNo.Length > 0,
                Detail = read.JobNo.Length > 0 ? read.JobNo : "No job number was found in the drawing text"
            });
            result.Checks.Add(new OperationCheckDto
            {
                Name = "Every part has a drawing template",
                Passed = read.Parts.All(p => p.Include),
                Detail = $"{read.Parts.Count(p => !p.Include)} of {read.Parts.Count} parts have no template"
            });

            return new OperationOutcome { Result = result };
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (IOException)
            {
                // The temporary copy is left for the operating system to clean up.
            }
        }
    }
}
