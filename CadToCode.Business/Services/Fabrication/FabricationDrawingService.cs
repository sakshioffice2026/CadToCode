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