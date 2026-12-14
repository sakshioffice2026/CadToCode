using CadToCode.Business.Services;
using CadToCode.Business.Services.Fabrication;
using CadToCode.Database;
using CadToCode.Database.Entities;
using CadToCode.Models.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using netDxf;
using netDxf.Entities;
using System;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Box = CadToCode.Business.Services.GeoBounds;
namespace Web.Controllers;

[Authorize]
public class DxfProcessingController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _cfg;

    public DxfProcessingController(ApplicationDbContext db, IWebHostEnvironment env, IConfiguration cfg)
    {
        _db = db;
        _env = env;
        _cfg = cfg;
    }

    private ComponentSettings Settings() =>
        _cfg.GetSection("ComponentSettings").Get<ComponentSettings>() ?? new ComponentSettings();

    [HttpGet]
    public IActionResult Index() => View();

    // ---------------------------------------------------------------- upload

    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(104_857_600)]
    public async Task<IActionResult> UploadGaDxf(IFormFile? file)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { success = false, message = "No file uploaded." });
        if (!Path.GetExtension(file.FileName).Equals(".dxf", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { success = false, message = "Only .dxf files are allowed." });

        var uploadsDir = Path.Combine(_env.WebRootPath, "uploads");
        Directory.CreateDirectory(uploadsDir);
        var storedName = $"{Guid.NewGuid():N}.dxf";
        var fullPath = Path.Combine(uploadsDir, storedName);

        await using (var fs = new FileStream(fullPath, FileMode.Create))
            await file.CopyToAsync(fs);

        var settings = Settings();
        Analysis analysis;
        try
        {
            var doc = DxfDocument.Load(fullPath) ?? throw new Exception("DXF file could not be parsed.");
            analysis = Analyze(doc, settings);
        }
        catch (Exception ex)
        {
            System.IO.File.Delete(fullPath);
            return BadRequest(new { success = false, message = "Could not read DXF: " + ex.Message });
        }

        var job = new DxfJob
        {
            OriginalFileName = Path.GetFileName(file.FileName),
            StoredFilePath = "uploads/" + storedName,
            Status = "Parsed"
        };
        foreach (var c in analysis.Components)
            job.Parts.Add(new ExtractedPart { LayerName = c.Key, EntityCount = c.Value.Count });

        _db.DxfJobs.Add(job);
        await _db.SaveChangesAsync();

        var rules = await _db.PartRules.ToDictionaryAsync(r => r.RuleKey);
        var items = new List<ReviewItem>();
        foreach (var c in analysis.Components)
        {
            var key = "C:" + c.Key;
            var item = new ReviewItem { Key = key, Kind = "component", Name = c.Key, Entities = c.Value.Count };
            ApplyRule(item, rules);
            items.Add(item);
        }
        foreach (var (c, key) in CalloutKeys(analysis, settings))
        {
            var item = new ReviewItem { Key = key, Kind = "callout", Name = c.Name, DrgNo = c.DrgNo };
            ApplyRule(item, rules);
            items.Add(item);
        }

        return Json(new { success = true, jobId = job.Id, layerCount = items.Count, items });
    }

    private sealed class ReviewItem
    {
        public string Key { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        public int Entities { get; set; }
        public string DrgNo { get; set; } = "";
        public bool Include { get; set; } = true;
        public string? MergeInto { get; set; }
    }

    private sealed class Selection
    {
        public string Key { get; set; } = "";
        public string? Name { get; set; }
        public bool Include { get; set; } = true;
        public string? MergeInto { get; set; }
    }

    private static void ApplyRule(ReviewItem item, Dictionary<string, PartRule> rules)
    {
        if (!rules.TryGetValue(item.Key, out var r)) return;
        if (!string.IsNullOrWhiteSpace(r.DisplayName)) item.Name = r.DisplayName!;
        item.Include = r.Include;
        item.MergeInto = r.MergeInto;
    }

    private static List<(Callout C, string Key)> CalloutKeys(Analysis a, ComponentSettings s)
    {
        var res = new List<(Callout, string)>();
        var seen = new Dictionary<string, int>();
        foreach (var c in a.Callouts)
        {
            var rule = RuleFor(c.Name, s);
            if (rule?.Component != null && a.Components.ContainsKey(rule.Component)) continue;
            var key = "K:" + c.Name + "|" + c.DrgNo;
            seen[key] = seen.TryGetValue(key, out var n) ? n + 1 : 1;
            if (seen[key] > 1) key += "#" + seen[key];
            res.Add((c, key));
        }
        return res;
    }

    // -------------------------------------------------------------- generate

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateManufacturingDrawings(int jobId, string? selections)
    {
        var job = await _db.DxfJobs.Include(j => j.Parts).FirstOrDefaultAsync(j => j.Id == jobId);
        if (job == null) return NotFound(new { success = false, message = "Job not found." });

        var src = Path.Combine(_env.WebRootPath, job.StoredFilePath.Replace('/', Path.DirectorySeparatorChar));
        if (!System.IO.File.Exists(src))
            return NotFound(new { success = false, message = "Original DXF file is missing." });

        var doc = DxfDocument.Load(src);
        if (doc == null) return BadRequest(new { success = false, message = "Could not read original DXF." });

        var settings = Settings();
        var analysis = Analyze(doc, settings);
        var assigned = AssignAnnotations(analysis, settings);

        var sels = new Dictionary<string, Selection>();
        if (!string.IsNullOrWhiteSpace(selections))
        {
            var list = System.Text.Json.JsonSerializer.Deserialize<List<Selection>>(selections,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
            foreach (var x in list) sels[x.Key] = x;
        }
        Selection? Sel(string key) => sels.TryGetValue(key, out var v) ? v : null;
        string Display(string key, string fallback) =>
            string.IsNullOrWhiteSpace(Sel(key)?.Name) ? fallback : Sel(key)!.Name!.Trim();

        var relDir = $"uploads/Drawings_Job_{jobId}";
        var outDir = Path.Combine(_env.WebRootPath, relDir.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(outDir);
        foreach (var old in Directory.GetFiles(outDir, "*.dxf")) System.IO.File.Delete(old);
        _db.GeneratedDrawings.RemoveRange(_db.GeneratedDrawings.Where(g => g.JobId == jobId));

        var results = new List<object>();
        var skipped = new List<string>(analysis.SkippedSmall);
        var index = 0;
        var ledger = new ManufacturingEntityLedger();

        var compDrg = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in analysis.Callouts)
        {
            var rule = RuleFor(c.Name, settings);
            if (rule?.Component != null && c.DrgNo.Length > 0) compDrg[rule.Component] = c.DrgNo;
        }

        // components, with optional merging into another component
        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in job.Parts.OrderBy(p => p.Id))
        {
            if (!analysis.Components.ContainsKey(part.LayerName)) { skipped.Add(part.LayerName); continue; }
            var sel = Sel("C:" + part.LayerName);
            if (sel != null && !sel.Include) continue;
            var target = part.LayerName;
            var mi = sel?.MergeInto;
            if (!string.IsNullOrEmpty(mi) && mi.StartsWith("C:"))
            {
                var t = mi.Substring(2);
                if (analysis.Components.ContainsKey(t) && !t.Equals(part.LayerName, StringComparison.OrdinalIgnoreCase)) target = t;
            }
            if (!groups.TryGetValue(target, out var members)) groups[target] = members = new List<string>();
            members.Add(part.LayerName);
        }

        foreach (var g in groups)
        {
            index++;
            var target = g.Key;
            var items = new List<EntityObject>();
            foreach (var member in g.Value)
            {
                foreach (var e in analysis.Components[member]) AddClone(items, e);
                foreach (var d in assigned.Dims[member])
                    if (d.Block != null)
                        foreach (var be in d.Block.Entities) AddDimensionClone(items, be);
                foreach (var t in assigned.Notes[member]) AddClone(items, t);
            }

            var title = Display("C:" + target, target);
            var drgNo = compDrg.TryGetValue(target, out var cd) ? cd : $"J{jobId}-{index:00}";
            var partDoc = new DxfDocument(doc.DrawingVariables.AcadVer);
            var count = BuildSheet(partDoc, items, title, drgNo, job.OriginalFileName, ledger);

            var fileName = $"{index:00}_{Sanitize(title)}.dxf";
            partDoc.Save(Path.Combine(outDir, fileName));

            _db.GeneratedDrawings.Add(new GeneratedDrawing
            {
                JobId = jobId,
                PartId = job.Parts.FirstOrDefault(p => p.LayerName.Equals(target, StringComparison.OrdinalIgnoreCase))?.Id,
                GroupName = title,
                FileName = fileName,
                FilePath = $"{relDir}/{fileName}"
            });
            results.Add(new
            {
                part = title,
                fileName,
                entities = count,
                sourceEntities = ledger.CountComponent(title),
                flagged = ledger.Count(title, ManufacturingEntityLedger.Flagged),
                removed = ledger.Count(title, ManufacturingEntityLedger.Removed),
                traces = ledger.Traces(title),
                url = $"/{relDir}/{fileName}"
            });
        }

        // callout and flange sheets
        foreach (var (c, key) in CalloutKeys(analysis, settings))
        {
            var sel = Sel(key);
            if (sel != null && !sel.Include) continue;
            var rule = RuleFor(c.Name, settings);

            var hw = rule != null && rule.HalfWidth > 0 ? rule.HalfWidth : settings.DefaultHalfSize;
            var hh = rule != null && rule.HalfHeight > 0 ? rule.HalfHeight : settings.DefaultHalfSize;
            double cx = c.X, cy = c.Y;
            if (rule != null && rule.Snap && !c.HasLeader)
                SnapToNearest(analysis, c.X, c.Y, rule.SnapMax, out cx, out cy);
            if (c.Name.Contains("FLANGE", StringComparison.OrdinalIgnoreCase)
                 && TryFlangeView(analysis, cx, cy, Math.Max(hw, hh) * 2.0, out var fx, out var fy, out var fr))
            {
                cx = fx;
                cy = fy;
                hw = hh = fr * 1.6;
            }
            var win = new Box();
            win.Add(cx - hw, cy - hh);
            win.Add(cx + hw, cy + hh);

            var items = CropEntities(analysis, win);
            if (items.Count == 0) { skipped.Add(c.Name); continue; }
            index++;

            var title = Display(key, c.Name);
            var drgNo = c.DrgNo.Length > 0 ? c.DrgNo : $"J{jobId}-{index:00}";
            var partDoc = new DxfDocument(doc.DrawingVariables.AcadVer);
            var count = BuildSheet(partDoc, items, title, drgNo, job.OriginalFileName, ledger);

            var fileName = $"{index:00}_{Sanitize((c.DrgNo.Length > 0 ? c.DrgNo + "_" : "") + title)}.dxf";
            partDoc.Save(Path.Combine(outDir, fileName));

            _db.GeneratedDrawings.Add(new GeneratedDrawing
            {
                JobId = jobId,
                PartId = null,
                GroupName = title,
                FileName = fileName,
                FilePath = $"{relDir}/{fileName}"
            });
            results.Add(new
            {
                part = title,
                fileName,
                entities = count,
                sourceEntities = ledger.CountComponent(title),
                flagged = ledger.Count(title, ManufacturingEntityLedger.Flagged),
                removed = ledger.Count(title, ManufacturingEntityLedger.Removed),
                traces = ledger.Traces(title),
                url = $"/{relDir}/{fileName}"
            });
        }

        // remember the engineer's choices for the next upload
        foreach (var x in sels.Values)
        {
            var r = await _db.PartRules.FindAsync(x.Key);
            if (r == null) { r = new PartRule { RuleKey = x.Key }; _db.PartRules.Add(r); }
            r.DisplayName = x.Name;
            r.Include = x.Include;
            r.MergeInto = x.MergeInto;
            r.UpdatedAt = DateTime.UtcNow;
        }

        job.Status = "Generated";
        await _db.SaveChangesAsync();
        return Json(new
        {
            unsupportedEntities = analysis.Unsupported.Select(u => new { type = u.Key, count = u.Value }),
            success = true,
            jobId,
            count = results.Count,
            files = results,
            skipped,
            skippedSmall = analysis.SkippedSmall,
            unmatchedDimensions = assigned.Unmatched,
            totalFlagged = ledger.Count(ManufacturingEntityLedger.Flagged),
            totalRemoved = ledger.Count(ManufacturingEntityLedger.Removed)
        });
    }

    [HttpGet]
    public async Task<IActionResult> DownloadAllZip(int jobId)
    {
        var items = await _db.GeneratedDrawings.Where(g => g.JobId == jobId).ToListAsync();
        if (items.Count == 0) return NotFound("No drawings generated for this job.");

        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            foreach (var d in items)
            {
                var p = Path.Combine(_env.WebRootPath, d.FilePath.Replace('/', Path.DirectorySeparatorChar));
                if (System.IO.File.Exists(p)) zip.CreateEntryFromFile(p, d.FileName);
            }
        }
        ms.Position = 0;
        return File(ms, "application/zip", $"Job_{jobId}_Manufacturing_Drawings.zip");
    }

    // ---------------------------------------------------------------- fabrication

    private string FabricationDirectory(int jobId) =>
        Path.Combine(_env.WebRootPath, "uploads", $"Fabrication_Job_{jobId}");

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ReadFabricationParts(int jobId, [FromServices] FabricationDrawingService fabrication)
    {
        var job = await _db.DxfJobs.FirstOrDefaultAsync(j => j.Id == jobId);
        if (job == null) return NotFound(new { success = false, message = "Job not found." });

        var src = Path.Combine(_env.WebRootPath, job.StoredFilePath.Replace('/', Path.DirectorySeparatorChar));
        if (!System.IO.File.Exists(src))
            return NotFound(new { success = false, message = "Original DXF file is missing." });

        try
        {
            var data = fabrication.ReadGa(src, jobId, job.OriginalFileName);
            return Json(new { success = true, jobId, jobNo = data.JobNo, parts = data.Parts, warnings = data.Warnings });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, message = "Could not read GA sizes: " + ex.Message });
        }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateFabricationDrawings(
        int jobId,
        string? payload,
        [FromServices] FabricationDrawingService fabrication,
        CancellationToken cancellationToken)
    {
        if (!await _db.DxfJobs.AnyAsync(j => j.Id == jobId, cancellationToken))
            return NotFound(new { success = false, message = "Job not found." });

        CadToCode.Models.Dtos.FabricationRequest? request = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(payload))
                request = System.Text.Json.JsonSerializer.Deserialize<CadToCode.Models.Dtos.FabricationRequest>(payload,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (System.Text.Json.JsonException)
        {
            return BadRequest(new { success = false, message = "Invalid part data." });
        }

        if (request == null)
            return BadRequest(new { success = false, message = "No part data received." });

        request.JobId = jobId;

        var result = await fabrication.GenerateAsync(
            request, FabricationDirectory(jobId), $"/uploads/Fabrication_Job_{jobId}", cancellationToken);

        if (!result.Success)
            return BadRequest(new { success = false, message = result.Error });

        return Json(new { success = true, jobId, files = result.Files, warnings = result.Warnings });
    }

    [HttpGet]
    public IActionResult DownloadFabricationZip(int jobId)
    {
        var dir = FabricationDirectory(jobId);
        var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.dxf") : Array.Empty<string>();
        if (files.Length == 0) return NotFound("No fabrication drawings generated for this job.");

        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            foreach (var file in files) zip.CreateEntryFromFile(file, Path.GetFileName(file));
        }
        ms.Position = 0;
        return File(ms, "application/zip", $"Job_{jobId}_Fabrication_Drawings.zip");
    }
    // -------------------------------------------------------------- analysis

    private sealed class Analysis
    {
        public Dictionary<string, int> Unsupported = new();
        public Dictionary<string, List<EntityObject>> Components = new(StringComparer.OrdinalIgnoreCase);
        public List<Dimension> Dimensions = new();
        public List<EntityObject> Notes = new();
        public List<string> SkippedSmall = new();
        public List<EntityObject> AllGeometry = new();
        public List<EntityObject> IgnoredGeometry = new();
        public List<Callout> Callouts = new();
    }

    private sealed class Callout
    {
        public string Name = "";
        public string DrgNo = "";
        public double X, Y;
        public bool HasLeader;
    }

    private sealed class Assigned
    {
        public Dictionary<string, List<Dimension>> Dims = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<EntityObject>> Notes = new(StringComparer.OrdinalIgnoreCase);
        public int Unmatched;
    }

    private static bool IsSupported(EntityObject e) =>
    e is Line || e is Polyline2D || e is Polyline3D || e is Circle || e is Arc ||
    e is Ellipse || e is Spline || e is Text || e is MText || e is netDxf.Entities.Point ||
    e is Hatch || e is Solid || e is Leader;
    private static void Flatten(EntityObject e, List<EntityObject> output, int depth)
    {
        if (e is Insert ins)
        {
            if (depth > 32) return;
            List<EntityObject> sub;
            try { sub = ins.Explode(); } catch { return; }
            foreach (var s in sub)
            {
                if (s.Layer.Name == "0") s.Layer = ins.Layer;
                Flatten(s, output, depth + 1);
            }
        }
        else output.Add(e);
    }

    private static Analysis Analyze(DxfDocument doc, ComponentSettings s)
    {
        var a = new Analysis();
        var flat = new List<EntityObject>();
        foreach (var e in doc.Entities.All.ToList()) Flatten(e, flat, 0);

        var leaders = new List<List<(double X, double Y)>>();
        var texts = new List<EntityObject>();
        foreach (var e in flat)
        {
            if (e is Leader ld) leaders.Add(ld.Vertexes.Select(v => ((double)v.X, (double)v.Y)).ToList());
            else if (e is Text || e is MText) texts.Add(e);
        }

        var ignore = new HashSet<string>(s.IgnoreLayers, StringComparer.OrdinalIgnoreCase);
        var ignoreRx = s.IgnoreLayerPatterns.Select(p => new Regex(p, RegexOptions.IgnoreCase)).ToList();
        var dimLayers = new HashSet<string>(s.DimensionLayers, StringComparer.OrdinalIgnoreCase);
        var mergeMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in s.Merge)
            foreach (var layer in m.Value) mergeMap[layer] = m.Key.ToUpperInvariant();
        var suffix = s.ViewSuffixes.Count > 0
            ? new Regex("(" + string.Join("|", s.ViewSuffixes.Select(Regex.Escape)) + ")+$", RegexOptions.IgnoreCase)
            : null;
        for (var i = 0; i < flat.Count; i++)
        {
            if (flat[i] is not Ellipse el) continue;

            var poly = el.ToPolyline2D(72);
            poly.Layer = el.Layer;
            poly.Color = el.Color;
            poly.Linetype = el.Linetype;
            poly.Lineweight = el.Lineweight;
            flat[i] = poly;
        }
        foreach (var e in flat)
        {
            
            var layer = e.Layer.Name;
            if (e is Dimension d) { a.Dimensions.Add(d); continue; }
            if ((e is Text || e is MText || e is Leader) && dimLayers.Contains(layer)) { a.Notes.Add(e); continue; }
            if (!IsSupported(e))
            {
                var kind = e.Type.ToString();
                a.Unsupported[kind] = a.Unsupported.TryGetValue(kind, out var cnt) ? cnt + 1 : 1;
                continue;
            }
            if (ignore.Contains(layer) || ignoreRx.Any(r => r.IsMatch(layer)))
            {
                if (!(e is Text || e is MText)) a.IgnoredGeometry.Add(e);
                continue;
            }
            a.AllGeometry.Add(e);

            string name;
            if (mergeMap.TryGetValue(layer, out var merged)) name = merged;
            else
            {
                name = (suffix != null ? suffix.Replace(layer, "") : layer).ToUpperInvariant();
                if (name.Length == 0) name = layer.ToUpperInvariant();
            }
            if (!a.Components.TryGetValue(name, out var list)) a.Components[name] = list = new List<EntityObject>();
            list.Add(e);
        }

        RestrictToMainRegion(a);
        foreach (var small in a.Components.Where(c => c.Value.Count < s.MinEntities).Select(c => c.Key).ToList())
        {
            a.Components.Remove(small);
            a.SkippedSmall.Add(small);
            RescueIgnoredGeometry(a, s);
        }

        ParseCallouts(a, texts, leaders, s);
        return a;
    }

    private static void RestrictToMainRegion(Analysis a)
    {
        const double cell = 2000.0;
        const int link = 3;

        var items = new List<(EntityObject Entity, long Cx, long Cy)>();

        foreach (var e in a.AllGeometry)
        {
            var b = BoxOf(e);
            if (!b.Valid) continue;

            items.Add((
                e,
                (long)Math.Floor((b.MinX + b.MaxX) / 2.0 / cell),
                (long)Math.Floor((b.MinY + b.MaxY) / 2.0 / cell)));
        }

        if (items.Count == 0) return;

        var counts = new Dictionary<(long, long), int>();
        foreach (var item in items)
        {
            var key = (item.Cx, item.Cy);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        var cluster = new Dictionary<(long, long), int>();
        var totals = new List<int>();

        foreach (var start in counts.Keys.ToList())
        {
            if (cluster.ContainsKey(start)) continue;

            var id = totals.Count;
            totals.Add(0);

            var queue = new Queue<(long, long)>();
            queue.Enqueue(start);
            cluster[start] = id;

            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                totals[id] += counts[cur];

                for (var dx = -link; dx <= link; dx++)
                {
                    for (var dy = -link; dy <= link; dy++)
                    {
                        var next = (cur.Item1 + dx, cur.Item2 + dy);
                        if (!counts.ContainsKey(next) || cluster.ContainsKey(next)) continue;

                        cluster[next] = id;
                        queue.Enqueue(next);
                    }
                }
            }
        }

        var main = totals.IndexOf(totals.Max());

        var stray = new HashSet<EntityObject>(
            items.Where(i => cluster[(i.Cx, i.Cy)] != main).Select(i => i.Entity));

        if (stray.Count == 0) return;

        a.AllGeometry.RemoveAll(stray.Contains);

        foreach (var list in a.Components.Values)
        {
            list.RemoveAll(stray.Contains);
        }
    }
    

    private static void RescueIgnoredGeometry(Analysis a, ComponentSettings s)
    {
        var rescue = new HashSet<string>(s.RescueLayers, StringComparer.OrdinalIgnoreCase);
        var candidates = a.IgnoredGeometry
            .Where(e => rescue.Contains(e.Layer.Name))
            .ToList();

        if (candidates.Count == 0 || a.Components.Count == 0) return;

        var reach = Math.Max(s.MatchTolerance, 1.0) * 3.0;
        var boxes = new Dictionary<string, List<Box>>(StringComparer.OrdinalIgnoreCase);

        foreach (var c in a.Components)
        {
            boxes[c.Key] = c.Value.Select(BoxOf).Where(b => b.Valid).ToList();
        }

        var rescued = new HashSet<EntityObject>();

        for (var pass = 0; pass < 5; pass++)
        {
            var movedThisPass = 0;

            foreach (var e in candidates)
            {
                if (rescued.Contains(e)) continue;

                var b = BoxOf(e);
                if (!b.Valid) continue;

                var cx = (b.MinX + b.MaxX) / 2.0;
                var cy = (b.MinY + b.MaxY) / 2.0;

                string? best = null;
                var bestDist = reach;

                foreach (var c in boxes)
                {
                    foreach (var cb in c.Value)
                    {
                        var dist = Math.Min(
                            cb.DistanceTo(cx, cy),
                            Math.Min(cb.DistanceTo(b.MinX, b.MinY), cb.DistanceTo(b.MaxX, b.MaxY)));

                        if (dist > bestDist) continue;

                        bestDist = dist;
                        best = c.Key;
                    }
                }

                if (best == null) continue;

                a.Components[best].Add(e);
                a.AllGeometry.Add(e);
                boxes[best].Add(b);
                rescued.Add(e);
                movedThisPass++;
            }

            if (movedThisPass == 0) break;
        }

        if (rescued.Count > 0)
        {
            a.IgnoredGeometry.RemoveAll(rescued.Contains);
        }
    }
    // -------------------------------------------------------------- callouts

    private static string StripMText(string raw)
    {
        var t = raw.Replace("\\P", "\n").Replace("\\~", " ");
        t = Regex.Replace(t, @"\\[A-Za-z][^;\\{}]*;", "");
        t = Regex.Replace(t, @"\\[LlOoKk]", "");
        return t.Replace("{", "").Replace("}", "");
    }

    private static double SegDist(double px, double py, (double X, double Y) a, (double X, double Y) b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len = dx * dx + dy * dy;
        var t = len == 0 ? 0 : Math.Max(0, Math.Min(1, ((px - a.X) * dx + (py - a.Y) * dy) / len));
        var cx = a.X + t * dx;
        var cy = a.Y + t * dy;
        return Math.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
    }

    private static void ParseCallouts(Analysis a, List<EntityObject> texts, List<List<(double X, double Y)>> leaders, ComponentSettings s)
    {
        var calloutRx = new Regex(s.CalloutRegex, RegexOptions.IgnoreCase);
        var labelRx = new Regex(s.LabelRegex, RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var seen = new HashSet<string>();

        foreach (var t in texts)
        {
            var raw = t is MText mt ? mt.Value : ((Text)t).Value;
            var pos = t is MText mt2 ? mt2.Position : ((Text)t).Position;
            var clean = StripMText(raw ?? "");
            var one = Regex.Replace(clean, @"\s+", " ").Trim();
            var m = calloutRx.Match(clean);
            var isLabel = !m.Success && one.Length > 0 && one.Length <= s.MaxLabelLength && labelRx.IsMatch(one);
            if (!m.Success && !isLabel) continue;

            List<(double X, double Y)>? bestLd = null;
            var bestD = double.MaxValue;
            foreach (var pts in leaders)
            {
                if (pts.Count < 2) continue;
                var d = SegDist(pos.X, pos.Y, pts[^2], pts[^1]);
                if (d < bestD) { bestD = d; bestLd = pts; }
            }

            double tipX = pos.X, tipY = pos.Y;
            var hasLeader = false;
            if (bestLd != null && bestD <= s.LeaderTolerance)
            {
                var chain = new List<(double X, double Y)>(bestLd);
                for (var pass = 0; pass < 3; pass++)
                    foreach (var other in leaders)
                    {
                        if (ReferenceEquals(other, bestLd)) continue;
                        if (!other.Any(v => chain.Any(c => Math.Abs(c.X - v.X) <= 5 && Math.Abs(c.Y - v.Y) <= 5))) continue;
                        foreach (var v in other) if (!chain.Contains(v)) chain.Add(v);
                    }
                var a0 = bestLd[^2];
                var b0 = bestLd[^1];
                var far = chain.OrderByDescending(v => SegDist(v.X, v.Y, a0, b0)).First();
                tipX = far.X;
                tipY = far.Y;
                hasLeader = true;
            }

            var lines = clean.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !calloutRx.IsMatch(l));
            var name = string.Join(" ", lines);
            if (name.Length == 0) continue;
            var drg = m.Success ? m.Groups[1].Value.Trim().TrimEnd('.') : "";
            if (!seen.Add(name + "|" + drg + "|" + Math.Round(tipX) + "|" + Math.Round(tipY))) continue;
            a.Callouts.Add(new Callout { Name = name, DrgNo = drg, X = tipX, Y = tipY, HasLeader = hasLeader });
        }
    }

    private static CalloutRule? RuleFor(string name, ComponentSettings s) =>
        s.Callouts.FirstOrDefault(r => Regex.IsMatch(name, r.Match, RegexOptions.IgnoreCase));

    private static void SnapToNearest(Analysis a, double x, double y, double max, out double cx, out double cy)
    {
        cx = x;
        cy = y;
        var best = max;
        foreach (var e in a.AllGeometry)
        {
            if (e is Text || e is MText) continue;
            var b = BoxOf(e);
            if (!b.Valid) continue;
            var d = b.DistanceTo(x, y);
            if (d < best)
            {
                best = d;
                cx = (b.MinX + b.MaxX) / 2;
                cy = (b.MinY + b.MaxY) / 2;
            }
        }
    }

    private static bool Inside(Box b, Box w) => ManufacturingGeometry.Inside(b, w);

    private static bool ClipLine(Line l, Box w, out EntityObject clipped) => ManufacturingGeometry.ClipLine(l, w, out clipped);

    private static List<EntityObject> CropEntities(Analysis a, Box win)
    {
        var list = new List<EntityObject>();
        var span = Math.Max(win.MaxX - win.MinX, win.MaxY - win.MinY);
        foreach (var e in a.AllGeometry.Concat(a.IgnoredGeometry))
        {
            if (e is Line l)
            {
                if (ClipLine(l, win, out var c)) list.Add(c);
                continue;
            }
            var b = BoxOf(e);
            if (!b.Valid) continue;
            if (e is Circle || e is Arc)
            {
                var cx = (b.MinX + b.MaxX) / 2;
                var cy = (b.MinY + b.MaxY) / 2;
                if (cx >= win.MinX && cx <= win.MaxX && cy >= win.MinY && cy <= win.MaxY && (b.MaxX - b.MinX) <= span)
                    AddClone(list, e);
                continue;
            }
            if (Inside(b, win)) AddClone(list, e);
        }
        foreach (var d in a.Dimensions)
        {
            if (d.Block == null) continue;

            var keep = Inside(BoxOfDimension(d), win)
                       || DimPoints(d).Any(p => p.X >= win.MinX && p.X <= win.MaxX && p.Y >= win.MinY && p.Y <= win.MaxY);
            if (!keep) continue;

            foreach (var be in d.Block.Entities) AddDimensionClone(list, be);
        }
        foreach (var n in a.Notes)
            if (Touches(BoxOf(n), win)) AddClone(list, n);
        return list;
    }

    private static bool Touches(Box b, Box w) =>
        b.Valid && b.MaxX >= w.MinX && b.MinX <= w.MaxX && b.MaxY >= w.MinY && b.MinY <= w.MaxY;

    private static bool TryFlangeView(Analysis a, double x, double y, double reach,
        out double cx, out double cy, out double radius)
    {
        cx = x;
        cy = y;
        radius = 0;

        var circles = a.AllGeometry.OfType<Circle>()
            .Where(c => Math.Abs(c.Center.X - x) <= reach && Math.Abs(c.Center.Y - y) <= reach)
            .ToList();
        var bestCount = 0;

        foreach (var c in circles)
        {
            var tol = c.Radius * 0.02 + 0.5;
            var group = circles
                .Where(o => Math.Abs(o.Center.X - c.Center.X) <= tol && Math.Abs(o.Center.Y - c.Center.Y) <= tol)
                .ToList();
            var maxR = group.Max(o => o.Radius);

            if (group.Count > bestCount || (group.Count == bestCount && maxR > radius))
            {
                bestCount = group.Count;
                cx = c.Center.X;
                cy = c.Center.Y;
                radius = maxR;
            }
        }

        return bestCount >= 3;
    }
    // ------------------------------------------------------------- geometry

    private static Box BoxOf(EntityObject e) => ManufacturingGeometry.BoxOf(e);

    private static Box BoxOfDimension(Dimension d) => ManufacturingGeometry.BoxOfDimension(d);

    private static List<(double X, double Y)> DimPoints(Dimension d)
    {
        var pts = new List<(double X, double Y)>();
        switch (d)
        {
            case LinearDimension ld:
                pts.Add((ld.FirstReferencePoint.X, ld.FirstReferencePoint.Y));
                pts.Add((ld.SecondReferencePoint.X, ld.SecondReferencePoint.Y));
                break;
            case AlignedDimension ad:
                pts.Add((ad.FirstReferencePoint.X, ad.FirstReferencePoint.Y));
                pts.Add((ad.SecondReferencePoint.X, ad.SecondReferencePoint.Y));
                break;
            default:
                var b = BoxOfDimension(d);
                if (b.Valid) pts.Add(((b.MinX + b.MaxX) / 2, (b.MinY + b.MaxY) / 2));
                break;
        }
        return pts;
    }

    private static Assigned AssignAnnotations(Analysis a, ComponentSettings s)
    {
        var res = new Assigned();
        var boxes = new Dictionary<string, List<Box>>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in a.Components)
        {
            res.Dims[c.Key] = new List<Dimension>();
            res.Notes[c.Key] = new List<EntityObject>();
            boxes[c.Key] = c.Value.Select(BoxOf).Where(b => b.Valid).ToList();
        }

        const double regionFactor = 30.0;

        foreach (var d in a.Dimensions)
        {
            var pts = DimPoints(d);
            string? best = null;
            var bestScore = 0;
            var bestTotal = double.MaxValue;
            string? nearKey = null;
            var nearTotal = double.MaxValue;

            foreach (var c in a.Components)
            {
                var score = 0;
                var total = 0.0;

                foreach (var p in pts)
                {
                    var nearest = double.MaxValue;

                    foreach (var b in boxes[c.Key])
                    {
                        var dist = b.DistanceTo(p.X, p.Y);
                        if (dist < nearest) nearest = dist;
                        if (nearest <= 0) break;
                    }

                    if (nearest <= s.MatchTolerance) score++;
                    total += nearest;
                }

                if (score > bestScore || (score == bestScore && score > 0 && total < bestTotal))
                {
                    best = c.Key;
                    bestScore = score;
                    bestTotal = total;
                }

                if (total < nearTotal)
                {
                    nearKey = c.Key;
                    nearTotal = total;
                }
            }

            if (best == null && nearKey != null && pts.Count > 0
                && nearTotal / pts.Count <= Math.Max(s.MatchTolerance, 1.0) * regionFactor)
            {
                best = nearKey;
            }

            if (best == null) res.Unmatched++; else res.Dims[best].Add(d);
        }

        foreach (var n in a.Notes)
        {
            var nb = BoxOf(n);
            if (!nb.Valid) continue;
            string? best = null;
            var bestDist = double.MaxValue;
            foreach (var c in a.Components)
                foreach (var b in boxes[c.Key])
                {
                    var dist = b.DistanceTo(nb.MinX, nb.MinY);
                    if (dist < bestDist) { bestDist = dist; best = c.Key; }
                }
            if (best != null && bestDist <= s.TextMaxDistance) res.Notes[best].Add(n);
        }
        return res;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<EntityObject, EntityObject> CloneSources = new();

    private static EntityObject? SourceOf(EntityObject clone) =>
        CloneSources.TryGetValue(clone, out var src) ? src : null;

    private static void AddClone(List<EntityObject> list, EntityObject e)
    {
        if (e.Clone() is EntityObject copy)
        {
            CloneSources.AddOrUpdate(copy, e);
            list.Add(copy);
        }
    }

    private static void AddDimensionClone(List<EntityObject> list, EntityObject e)
    {
        if (e.Clone() is EntityObject copy)
        {
            copy.Color = AciColor.Blue;
            CloneSources.AddOrUpdate(copy, e);
            list.Add(copy);
        }
    }

    private static List<EntityObject> DropOutliers(List<EntityObject> items, ManufacturingEntityLedger? ledger = null)
    {
        var cx = new List<double>();
        var cy = new List<double>();

        foreach (var e in items)
        {
            var b = BoxOf(e);
            if (!b.Valid) continue;
            cx.Add((b.MinX + b.MaxX) / 2);
            cy.Add((b.MinY + b.MaxY) / 2);
        }

        if (cx.Count < 10 || ledger == null) return items;

        cx.Sort();
        cy.Sort();
        double P(List<double> v, double q) => v[(int)Math.Round((v.Count - 1) * q)];
        double x0 = P(cx, 0.1), x1 = P(cx, 0.9), y0 = P(cy, 0.1), y1 = P(cy, 0.9);
        double sx = Math.Max(x1 - x0, 1), sy = Math.Max(y1 - y0, 1);

        foreach (var e in items)
        {
            var b = BoxOf(e);
            if (!b.Valid) continue;
            var mx = (b.MinX + b.MaxX) / 2;
            var my = (b.MinY + b.MaxY) / 2;
            if (mx < x0 - sx || mx > x1 + sx || my < y0 - sy || my > y1 + sy)
                ledger.Mark(e, ManufacturingEntityLedger.Flagged, "Centre is outside the 10th-90th percentile range of this sheet. Kept in the drawing.");
        }

        return items;
    }

    // ----------------------------------------------------------------- sheet

    private static int BuildSheet(DxfDocument doc, List<EntityObject> items, string partName, string drgNo, string gaFile, ManufacturingEntityLedger? ledger = null)
    {
        if (ledger != null)
        {
            foreach (var item in items) ledger.Register(item, SourceOf(item), partName);
        }

        items = DropOutliers(items, ledger);
        var bounds = new Box();
        foreach (var e in items)
            if (e is not netDxf.Entities.Point) bounds.Add(BoxOf(e));
        if (!bounds.Valid) foreach (var e in items) bounds.Add(BoxOf(e));
        if (!bounds.Valid) { bounds.Add(0, 0); bounds.Add(100, 100); }
        var w = bounds.MaxX - bounds.MinX;
        var h = bounds.MaxY - bounds.MinY;
        var sc = Math.Max(Math.Max(w, h), 1.0);
        var margin = sc * 0.04;
        var th = Math.Min(sc * 0.012, Math.Max(w, 1.0) / 40);
        var tbH = th * 1.8 * 6 + th;
        ScaleDimensionText(items, th);
        if (gaFile.Length > 38) gaFile = gaFile.Substring(0, 35) + "...";

        var shift = new Vector3(margin - bounds.MinX, tbH + margin - bounds.MinY, 0);
        foreach (var e in items)
        {
            e.TransformBy(Matrix3.Identity, shift);
            doc.Entities.Add(e);
        }

        var sheetW = w + 2 * margin;
        var sheetH = h + 2 * margin + tbH;
        var layer = new netDxf.Tables.Layer("TITLEBLOCK");

        void Rect(double x0, double y0, double x1, double y1)
        {
            var pl = new Polyline2D(new List<Vector2>
            {
                new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x1, y1), new Vector2(x0, y1)
            }, true);
            pl.Layer = layer;
            doc.Entities.Add(pl);
        }

        void Label(string text, double x, double y)
        {
            var t = new Text(text, new Vector2(x, y), th);
            t.Layer = layer;
            doc.Entities.Add(t);
        }

        Rect(0, 0, sheetW, sheetH);
        Rect(0, 0, sheetW, tbH);
        var tx = Math.Min(margin * 0.5, th);
        var rows = new[]
        {
            $"PART: {partName}",
            $"DRG NO: {drgNo}",
            $"GA FILE: {gaFile}",
            "SCALE: NTS",
            "MATERIAL:",
            $"DATE: {DateTime.UtcNow:yyyy-MM-dd}"
        };
        for (var i = 0; i < rows.Length; i++)
            Label(rows[i], tx, tbH - th * 0.5 - th * 1.8 * (i + 1) + th * 0.8);

        return items.Count;
    }

    private static void ScaleDimensionText(List<EntityObject> items, double th)
    {
        foreach (var e in items)
        {
            if (e is not Dimension dim) continue;

            var current = dim.Style.TextHeight * dim.Style.DimScaleOverall;
            if (current >= th * 0.5 && current <= th * 2.0) continue;

            SetDimOverride(dim, netDxf.Tables.DimensionStyleOverrideType.DimScaleOverall, 1.0);
            SetDimOverride(dim, netDxf.Tables.DimensionStyleOverrideType.TextHeight, th);
            SetDimOverride(dim, netDxf.Tables.DimensionStyleOverrideType.ArrowSize, th);
        }
    }

    private static void SetDimOverride(Dimension dim, netDxf.Tables.DimensionStyleOverrideType type, double value)
    {
        dim.StyleOverrides.Remove(type);
        dim.StyleOverrides.Add(type, value);
    }
    private static string Sanitize(string name)
    {
        return Regex.Replace(name, @"[^A-Za-z0-9_.\-]+", "_").Trim('_');
    }
}