using System.ComponentModel.DataAnnotations;

namespace CadToCode.Models.Dtos;

public class UnitConfirmationDto : IValidatableObject
{
    private static readonly string[] Units = { "Millimeter", "Centimeter", "Meter", "Inch", "Foot" };

    [Range(1, int.MaxValue)]
    public int FileId { get; set; }

    [Required]
    public string Unit { get; set; } = string.Empty;

    [Range(0.000001, 1000000)]
    public decimal ScaleFactor { get; set; } = 1m;

    public List<KnownDimensionDto> KnownDimensions { get; set; } = new();

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Units.Contains(Unit))
        {
            yield return new ValidationResult("Choose a supported unit.", new[] { nameof(Unit) });
        }
    }
}

public class KnownDimensionDto
{
    [Range(0.000001, double.MaxValue)]
    public double PixelLength { get; set; }

    [Range(0.000001, 1000000)]
    public double LengthMm { get; set; }
}
