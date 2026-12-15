using System.Globalization;
using CadToCode.Business.Geometry;
using CadToCode.Database.Enums;
using CadToCode.Models.Constants;
using CadToCode.Models.Dtos;

namespace CadToCode.Business.Operations;

public sealed class WeightCogOperation : IOperation
{
    /// <summary>Density in kg/m3. Typed by the user together with the material name, never looked up or assumed.</summary>
    public const string DensityKgM3Key = "density-kg-m3";

    private const double MaxThicknessMm = 1000;
    private const double MaxDensityKgM3 = 25000;
    private const int MaxMaterialLength = 60;

    public string Key => OperationKeys.WeightCog;

    public string DisplayName => "Weight and centre of gravity";

    public IReadOnlyCollection<FileKind> SupportedKinds { get; } = new[] { FileKind.Dxf };

    public IReadOnlyList<OperationInputSpec> GetInputs(FileKind kind) => new[]
    {
        new OperationInputSpec
        {
            Key = OperationParameterKeys.Material,
            Label = "Material",
            Type = OperationInputType.Text,
            Required = true,
            Hint = $"Name of the material. Up to {MaxMaterialLength} characters."
        },
        new OperationInputSpec
        {
            Key = OperationParameterKeys.ThicknessMm,
            Label = "Thickness (mm)",
            Type = OperationInputType.Number,
            Required = true,
            Hint = "Uniform plate thickness in millimetres."
        },
        new OperationInputSpec
        {
            Key = DensityKgM3Key,
            Label = "Density (kg/m3)",
            Type = OperationInputType.Number,
            Required = true,
            Hint = "Density of the material in kilograms per cubic metre."
        }
    };

    public string? Validate(OperationContext context)
    {
        if (!context.HasGeometry)
        {
            return "The drawing could not be read.";
        }

        return ReadInputs(context.Request, out _, out _, out _, out var error) ? null : error;
    }

    public Task<OperationOutcome> ExecuteAsync(OperationContext context, CancellationToken cancellationToken = default)
    {
        var document = context.Document;
        if (document is null)
        {
            return Task.FromResult(OperationOutcome.Failed("The drawing could not be read."));
        }

        if (!ReadInputs(context.Request, out var material, out var thickness, out var density, out var error))
        {
            return Task.FromResult(OperationOutcome.Failed(error!));
        }

        var loops = LoopBuilder.Build(document, cancellationToken);
        if (loops.Regions.Count == 0)
        {
            return Task.FromResult(OperationOutcome.Failed("No closed outlines were found in the drawing."));
        }

        double totalArea = 0;
        double momentX = 0;
        double momentY = 0;
        var cutouts = 0;

        foreach (var region in loops.Regions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var outerArea = region.Outer.Area;
            var regionArea = outerArea;
            var regionMomentX = outerArea * region.Outer.Centroid.X;
            var regionMomentY = outerArea * region.Outer.Centroid.Y;

            foreach (var hole in region.Holes)
            {
                regionArea -= hole.Area;
                regionMomentX -= hole.Area * hole.Centroid.X;
                regionMomentY -= hole.Area * hole.Centroid.Y;
                cutouts++;
            }

            if (regionArea <= 0)
            {
                continue;
            }

            totalArea += regionArea;
            momentX += regionMomentX;
            momentY += regionMomentY;
        }

        if (totalArea <= 1e-9)
        {
            return Task.FromResult(OperationOutcome.Failed("The closed outlines enclose no material."));
        }

        var centroidX = momentX / totalArea;
        var centroidY = momentY / totalArea;
        var volumeMm3 = totalArea * thickness;
        var massKg = volumeMm3 * 1e-9 * density;

        if (!double.IsFinite(massKg) || !double.IsFinite(centroidX) || !double.IsFinite(centroidY))
        {
            return Task.FromResult(OperationOutcome.Failed("The result could not be calculated from this drawing."));
        }

        var result = new OperationResultDto
        {
            Success = true,
            Operation = DisplayName,
            FileId = context.File.Id,
            IsVerified = context.File.Kind == FileKind.Dxf,
            Columns = new List<string> { "Item", "Value", "Unit" },
            Warnings = document.Warnings.ToList()
        };

        result.Rows.Add(Row("Material", material, string.Empty));
        result.Rows.Add(Row("Thickness", Format(thickness), "mm"));
        result.Rows.Add(Row("Density", Format(density), "kg/m3"));
        result.Rows.Add(Row("Parts counted", loops.Regions.Count.ToString(CultureInfo.InvariantCulture), string.Empty));
        result.Rows.Add(Row("Cut-outs subtracted", cutouts.ToString(CultureInfo.InvariantCulture), string.Empty));
        result.Rows.Add(Row("Net area", Format(totalArea), "mm2"));
        result.Rows.Add(Row("Volume", Format(volumeMm3), "mm3"));
        result.Rows.Add(Row("Mass", Format(massKg), "kg"));
        result.Rows.Add(Row("Centre of gravity X", Format(centroidX), "mm"));
        result.Rows.Add(Row("Centre of gravity Y", Format(centroidY), "mm"));

        result.Checks.Add(new OperationCheckDto
        {
            Name = "All lines belong to closed outlines",
            Passed = loops.OpenEdges == 0,
            Detail = $"{loops.OpenEdges} open edges ignored"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "No branched outlines",
            Passed = loops.BranchedOutlines == 0,
            Detail = $"{loops.BranchedOutlines} branched outlines not counted"
        });
        result.Checks.Add(new OperationCheckDto
        {
            Name = "Duplicate entities",
            Passed = true,
            Detail = $"{loops.DuplicatesRemoved} removed"
        });

        if (loops.OpenEdges > 0 || loops.BranchedOutlines > 0)
        {
            result.Warnings.Add("Some geometry was not part of a closed outline, so the mass and centre of gravity may be incomplete.");
        }

        result.Warnings.Add("Assumes one uniform thickness and the same material for every outline in the drawing.");

        return Task.FromResult(new OperationOutcome { Result = result });
    }

    private static bool ReadInputs(
        OperationRequestDto request,
        out string material,
        out double thickness,
        out double density,
        out string? error)
    {
        material = string.Empty;
        thickness = 0;
        density = 0;
        error = null;

        var materialText = request.GetString(OperationParameterKeys.Material);
        if (materialText is null)
        {
            error = "Enter the material.";
            return false;
        }

        if (materialText.Length > MaxMaterialLength)
        {
            error = $"The material name must be {MaxMaterialLength} characters or fewer.";
            return false;
        }

        var thicknessValue = request.GetDouble(OperationParameterKeys.ThicknessMm);
        if (thicknessValue is null)
        {
            error = "Enter the thickness in millimetres.";
            return false;
        }

        if (thicknessValue <= 0 || thicknessValue > MaxThicknessMm)
        {
            error = $"The thickness must be greater than 0 and no more than {MaxThicknessMm.ToString("0", CultureInfo.InvariantCulture)} mm.";
            return false;
        }

        var densityValue = request.GetDouble(DensityKgM3Key);
        if (densityValue is null)
        {
            error = "Enter the density in kg/m3.";
            return false;
        }

        if (densityValue <= 0 || densityValue > MaxDensityKgM3)
        {
            error = $"The density must be greater than 0 and no more than {MaxDensityKgM3.ToString("0", CultureInfo.InvariantCulture)} kg/m3.";
            return false;
        }

        material = materialText;
        thickness = thicknessValue.Value;
        density = densityValue.Value;
        return true;
    }

    private static List<string> Row(string item, string value, string unit) => new() { item, value, unit };

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
