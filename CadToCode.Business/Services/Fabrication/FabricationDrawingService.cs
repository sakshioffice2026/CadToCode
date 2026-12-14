using System.Text.RegularExpressions;
using CadToCode.Business.Interfaces;
using CadToCode.Database;
using CadToCode.Models.Dtos;
using Microsoft.EntityFrameworkCore;
using netDxf;

namespace CadToCode.Business.Services.Fabrication;

public sealed class FabricationDrawingService
{
    private readonly ApplicationDbContext _db;
    private readonly GaParameterReader _reader;
    private readonly Dictionary<string, IPartDrawingTemplate> _templates;

    public FabricationDrawingService(
        ApplicationDbContext db,
        GaParameterReader reader,
        IEnumerable<IPartDrawingTemplate> templates)
    {
        _db = db;
        _reader = reader;
        _templates = templates.ToDictionary(t => t.DrawingCode, StringComparer.OrdinalIgnoreCase);
    }

    public FabricationGaReadResult ReadGa(string gaPath, int jobId, string? sourceName = null)
    {
        var document = DxfDocument.Load(gaPath)
                       ?? throw new InvalidOperationException("The GA DXF could not be read.");

        var result = _reader.Read(document, jobId, sourceName);

        foreach (var part in result.Parts.Where(p => !_templates.ContainsKey(p.DrawingCode)))
        {
            part.Include = false;
            result.Warnings.Add($"{part.Name}: drawing template is not available yet.");
        }

        return result;
    }

    public async Task<FabricationResult> GenerateAsync(
        FabricationRequest request,
        string outputDirectory,
        string urlBase,
        CancellationToken cancellationToken = default)
    {
        var result = new FabricationResult { JobId = request.JobId };
        var selected = request.Parts.Where(p => p.Include).ToList();

        if (selected.Count == 0)
        {
            result.Error = "Select at least one part.";
            return result;
        }

        var impellerOd = request.Parts
            .Where(p => p.DrawingCode == FabricationDrawingCodes.Impeller)
            .Select(p => p.Sizes.TryGetValue(FabricationSizeKeys.ImpellerOuterDiameter, out var od) ? od : 0.0)
            .FirstOrDefault();

        if (impellerOd > 0)
        {
            foreach (var dependent in selected.Where(p =>
                         p.DrawingCode == FabricationDrawingCodes.Hub ||
                         p.DrawingCode == FabricationDrawingCodes.BlowerDetails))
            {
                dependent.Sizes[FabricationSizeKeys.ImpellerOuterDiameter] = impellerOd;
            }
        }

        Directory.CreateDirectory(outputDirectory);

        foreach (var old in Directory.GetFiles(outputDirectory, "*.dxf"))
        {
            File.Delete(old);
        }

        foreach (var part in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!_templates.TryGetValue(part.DrawingCode, out var template))
            {
                result.Warnings.Add($"{part.Name}: drawing template is not available yet.");
                continue;
            }

            try
            {
                var rules = await LoadRulesAsync(part.DrawingCode, cancellationToken).ConfigureAwait(false);

                if (part.DrawingCode == FabricationDrawingCodes.Hub || part.DrawingCode == FabricationDrawingCodes.BlowerDetails)
                {
                    var impellerRules = await LoadRulesAsync(FabricationDrawingCodes.Impeller, cancellationToken).ConfigureAwait(false);
                    var referenceOd = impellerRules.Number("outer_dia");
                    rules.Numbers["ref_impeller_od"] = referenceOd;

                    if (part.DrawingCode == FabricationDrawingCodes.BlowerDetails)
                    {
                        var k = part.Size(FabricationSizeKeys.ImpellerOuterDiameter) / referenceOd;

                        foreach (var key in new[]
                        {
                            "casing_width", "casing_below_centre", "casing_above_centre", "casing_outlet_width",
                            "scroll_length", "scroll_width", "big_flange_od", "big_flange_pcd", "inlet_bore",
                            "stiffener_ring_id", "frame_length", "frame_width", "frame_inner_width",
                            "jplate_bottom", "jplate_top", "jplate_height", "oplate_width", "oplate_height",
                            "pedestal_width", "pedestal_height", "base_cross_length",
                            "inlet_flange_od", "inlet_flange_id", "inlet_flange_pcd",
                            "tp_flange_od", "tp_flange_id", "tp_flange_pcd",
                            "outlet_outer_width", "outlet_outer_height", "outlet_inner_width", "outlet_inner_height",
                            "cutoff_length_1", "cutoff_length_2", "door_width", "door_height",
                            "lifting_length", "lifting_width", "inlet_ring_length", "mesh_dia"
                        })
                        {
                            if (rules.Numbers.TryGetValue(key, out var value)) rules.Numbers[key] = value * k;
                        }
                    }
                }
                var titleBlock = TitleBlockFor(request.TitleBlock, part, template, request.Parts);
                var document = template.Build(part, rules, titleBlock);
                var fileName = Sanitize($"{titleBlock.DrawingNo}_{part.Name}") + ".dxf";

                if (!document.Save(Path.Combine(outputDirectory, fileName)))
                {
                    result.Warnings.Add($"{part.Name}: the DXF file could not be saved.");
                    continue;
                }

                result.Files.Add(new FabricationDrawingFile
                {
                    DrawingCode = part.DrawingCode,
                    Name = part.Name,
                    DrawingNo = titleBlock.DrawingNo,
                    FileName = fileName,
                    Url = $"{urlBase.TrimEnd('/')}/{Uri.EscapeDataString(fileName)}"
                });

                if (rules.UnverifiedKeys.Count > 0)
                {
                    result.Warnings.Add(
                        $"{part.Name}: {rules.UnverifiedKeys.Count} fabrication rule(s) are not verified. Get the drawing checked before manufacturing.");
                }
            }
            catch (InvalidOperationException ex)
            {
                result.Warnings.Add($"{part.Name}: {ex.Message}");
            }
        }

        result.Success = result.Files.Count > 0;

        if (!result.Success)
        {
            result.Error = result.Warnings.Count > 0
                ? string.Join(" ", result.Warnings)
                : "No drawings were generated.";
        }

        return result;
    }

    private async Task<FabricationRuleSet> LoadRulesAsync(string drawingCode, CancellationToken cancellationToken)
    {
        var rows = await _db.FabricationRules
            .AsNoTracking()
            .Where(r => r.DrawingCode == drawingCode)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (rows.Count == 0)
        {
            throw new InvalidOperationException($"No fabrication rules found for drawing {drawingCode}.");
        }

        var rules = new FabricationRuleSet();

        foreach (var row in rows)
        {
            if (row.RuleValue.HasValue) rules.Numbers[row.RuleKey] = (double)row.RuleValue.Value;
            if (!string.IsNullOrWhiteSpace(row.TextValue)) rules.Texts[row.RuleKey] = row.TextValue;
            if (!row.IsVerified) rules.UnverifiedKeys.Add(row.RuleKey);
        }

        return rules;
    }

    private static FabricationTitleBlock TitleBlockFor(
    FabricationTitleBlock source,
    FabricationPartInput part,
    IPartDrawingTemplate template,
    IEnumerable<FabricationPartInput> allParts)
    {
        var drawingNo = part.DrawingNo;

        if (string.IsNullOrWhiteSpace(drawingNo))
        {
            var prefix = string.Empty;

            foreach (var other in allParts)
            {
                var m = Regex.Match(
                    other.DrawingNo ?? string.Empty,
                    @"^(.+-)\d{2}$");

                if (m.Success)
                {
                    prefix = m.Groups[1].Value;
                    break;
                }
            }

            drawingNo = !string.IsNullOrEmpty(prefix)
                ? prefix + part.DrawingCode
                : string.IsNullOrWhiteSpace(source.JobNo)
                    ? part.DrawingCode
                    : $"{source.JobNo}-{part.DrawingCode}";
        }

        return new FabricationTitleBlock
        {
            CompanyName = source.CompanyName,
            JobNo = source.JobNo,
            DrawingNo = drawingNo,
            Title = template.Title,
            Client = source.Client,
            Project = source.Project,
            PoNo = source.PoNo,
            Model = source.Model,
            DrawnBy = source.DrawnBy,
            CheckedBy = source.CheckedBy,
            ApprovedBy = source.ApprovedBy,
            Revision = source.Revision,
            Scale = source.Scale,
            Date = source.Date
        };
    }

    private static string Sanitize(string name)
    {
        var clean = Regex.Replace(name, @"[^A-Za-z0-9_.\-]+", "_").Trim('_', '.');
        return clean.Length == 0 ? "Drawing" : clean;
    }
} 