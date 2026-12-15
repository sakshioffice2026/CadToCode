using CadToCode.Business.Geometry;
using CadToCode.Business.Interfaces;
using CadToCode.Database.Enums;

namespace CadToCode.Business.Conversion;

public sealed class CadSourceResult
{
    public bool Success { get; init; }

    public string? ErrorMessage { get; init; }

    /// <summary>Geometry in millimetres.</summary>
    public CadDocument? Document { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    public static CadSourceResult Failed(string message) => new() { Success = false, ErrorMessage = message };
}

/// <summary>
/// Reads the source of a conversion as geometry in millimetres. A DWG is first written as DXF by the external converter.
/// Used by every converter that draws or lists entities, so they all see the same geometry.
/// </summary>
public interface ICadSourceReader
{
    Task<CadSourceResult> ReadAsync(ConversionContext context, CancellationToken cancellationToken = default);
}

public sealed class CadSourceReader : ICadSourceReader
{
    private const string DwgReadVersion = "ACAD2018";

    private readonly IFileStorageService _storage;
    private readonly DxfDocumentReader _reader;
    private readonly IDwgEngine _engine;

    public CadSourceReader(IFileStorageService storage, DxfDocumentReader reader, IDwgEngine engine)
    {
        _storage = storage;
        _reader = reader;
        _engine = engine;
    }

    public async Task<CadSourceResult> ReadAsync(ConversionContext context, CancellationToken cancellationToken = default)
    {
        var kind = context.File.Kind;

        if (kind != FileKind.Dxf && kind != FileKind.Dwg)
        {
            return CadSourceResult.Failed("Only DXF and DWG drawings can be exported with this converter.");
        }

        if (!context.HasConfirmedUnits)
        {
            return CadSourceResult.Failed("Confirm units and scale before converting.");
        }

        if (kind == FileKind.Dwg && !_engine.IsConfigured)
        {
            return CadSourceResult.Failed(
                "DWG is a closed format and no DWG converter is configured. Ask an administrator to set ConverterOptions:DwgConverterPath, or export the drawing as DXF.");
        }

        var stream = await _storage.OpenReadAsync(context.File.StoredFilePath, cancellationToken);
        if (stream is null)
        {
            return CadSourceResult.Failed("The stored file could not be found.");
        }

        CadDocument document;

        await using (stream)
        {
            try
            {
                if (kind == FileKind.Dwg)
                {
                    var converted = await _engine.DwgToDxfAsync(stream, DwgReadVersion, cancellationToken);
                    if (!converted.Success || converted.Bytes is null)
                    {
                        return CadSourceResult.Failed(converted.Error ?? "The DWG converter could not read this file.");
                    }

                    using var dxf = new MemoryStream(converted.Bytes, writable: false);
                    document = await _reader.ReadAsync(dxf, context.MillimetersPerUnit, cancellationToken);
                }
                else
                {
                    document = await _reader.ReadAsync(stream, context.MillimetersPerUnit, cancellationToken);
                }
            }
            catch (InvalidOperationException ex)
            {
                return CadSourceResult.Failed(ex.Message);
            }
        }

        if (document.Entities.Count == 0)
        {
            return CadSourceResult.Failed("The drawing has no entities that can be exported.");
        }

        var warnings = new List<string>(document.Warnings);
        foreach (var skipped in document.Skipped.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
        {
            warnings.Add($"{skipped.Value} {skipped.Key} entities are not supported and were left out.");
        }

        return new CadSourceResult
        {
            Success = true,
            Document = document,
            Warnings = warnings
        };
    }
}
