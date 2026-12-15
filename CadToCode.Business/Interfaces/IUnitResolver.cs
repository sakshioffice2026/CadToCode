using CadToCode.Database.Enums;
using CadToCode.Models.Dtos;

namespace CadToCode.Business.Interfaces;

public sealed class UnitResolution
{
    public bool IsValid { get; init; }
    public string? ErrorMessage { get; init; }
    public string Unit { get; init; } = string.Empty;
    public decimal ScaleFactor { get; init; } = 1m;
    public double? ErrorPercent { get; init; }
}

public interface IUnitResolver
{
    bool TryGetMillimetersPerUnit(string unit, out double millimeters);

    UnitResolution Resolve(FileKind kind, UnitConfirmationDto confirmation);
}