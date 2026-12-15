using CadToCode.Business.Geometry;
using CadToCode.Database.Entities;
using CadToCode.Models.Dtos;

namespace CadToCode.Business.Operations;

public sealed class OperationContext
{
    public OperationContext(FileRecord file, OperationRequestDto request)
    {
        File = file;
        Request = request;
    }

    public FileRecord File { get; }

    public OperationRequestDto Request { get; }

    /// <summary>
    /// Millimetres per drawing unit, from the units the user confirmed.
    /// Zero until units are confirmed. Operations must refuse to run while it is zero.
    /// </summary>
    public double MillimetersPerUnit { get; init; }

    /// <summary>Geometry in millimetres. Null for files that are not read as geometry (image, pdf).</summary>
    public CadDocument? Document { get; init; }

    public bool HasConfirmedUnits => MillimetersPerUnit > 0 && File.IsUnitsConfirmed;

    public bool HasGeometry => Document is not null;
}
