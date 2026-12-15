using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using CadToCode.Business.Interfaces;
using CadToCode.Business.Jobs;
using CadToCode.Business.Operations;
using CadToCode.Database.Entities;
using CadToCode.Database.Enums;
using CadToCode.Models.Dtos;
using CadToCode.Models.Options;
using CadToCode.Repositories.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Web.Models;

namespace Web.Controllers;

[Authorize]
public class FilesController : Controller
{
    private const string OperatorRole = "Operator";
    private const long MaxRequestBytes = 22L * 1024 * 1024;
    private const int MaxParameterLength = 500;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IFileStorageService _storage;
    private readonly IFileInspector _inspector;
    private readonly IUnitResolver _unitResolver;
    private readonly IOperationRegistry _registry;
    private readonly IJobQueue _queue;
    private readonly UploadOptions _options;
    private readonly ILogger<FilesController> _logger;

    public FilesController(
        IUnitOfWork unitOfWork,
        IFileStorageService storage,
        IFileInspector inspector,
        IUnitResolver unitResolver,
        IOperationRegistry registry,
        IJobQueue queue,
        IOptions<UploadOptions> options,
        ILogger<FilesController> logger)
    {
        _unitOfWork = unitOfWork;
        _storage = storage;
        _inspector = inspector;
        _unitResolver = unitResolver;
        _registry = registry;
        _queue = queue;
        _options = options.Value;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Index(int? id, CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        var recent = await _unitOfWork.FileRecords.GetRecentAsync(userId, cancellationToken: cancellationToken);
        var current = id is null
            ? null
            : await _unitOfWork.FileRecords.GetByIdAsync(id.Value, userId, cancellationToken);

        if (id is not null && current is null)
        {
            return NotFound();
        }

        var model = new FilesViewModel
        {
            Current = current is null ? null : ToSummary(current),
            Recent = recent.Select(ToSummary).ToList(),
            CanUpload = User.IsInRole(OperatorRole),
            MaxFileSizeMb = _options.MaxFileSizeMb,
            AllowedExtensions = _options.AllowedExtensions,
            ErrorMessage = TempData["FilesError"] as string,
            SuccessMessage = TempData["FilesSuccess"] as string
        };

        if (model.Current is not null)
        {
            model.Current.Warnings = (TempData["FilesWarnings"] as string)?
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .ToList() ?? new List<string>();

            model.Confirmation = new UnitConfirmationDto
            {
                FileId = model.Current.Id,
                Unit = model.Current.ConfirmedUnit ?? model.Current.DetectedUnit ?? "Millimeter",
                ScaleFactor = model.Current.ScaleFactor ?? 1m
            };
        }

        return View(model);
    }

    [HttpPost]
    [Authorize(Roles = OperatorRole)]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(MaxRequestBytes)]
    public async Task<IActionResult> Upload(IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
        {
            return Fail("Choose a file to upload.");
        }

        if (file.Length > (long)_options.MaxFileSizeMb * 1024 * 1024)
        {
            return Fail($"The file exceeds the {_options.MaxFileSizeMb} MB limit.");
        }

        var originalName = Path.GetFileName(file.FileName);
        if (originalName.Length > 260)
        {
            return Fail("The file name is too long.");
        }

        FileInspectionResult inspection;
        await using (var stream = file.OpenReadStream())
        {
            inspection = await _inspector.InspectAsync(stream, originalName, cancellationToken);
        }

        if (!inspection.IsSupported)
        {
            return Fail(inspection.ErrorMessage ?? "The file is not supported.");
        }

        var storedName = Path.GetFileNameWithoutExtension(originalName) + ExtensionFor(inspection.Kind, originalName);
        string storedPath;

        try
        {
            await using var stream = file.OpenReadStream();
            storedPath = await _storage.SaveAsync(stream, storedName, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            return Fail(ex.Message);
        }

        var record = new FileRecord
        {
            OriginalFileName = originalName,
            StoredFilePath = storedPath,
            Kind = inspection.Kind,
            TrustLevel = inspection.TrustLevel,
            FileSizeBytes = file.Length,
            EntityCount = inspection.EntityCount,
            LayerCount = inspection.LayerCount,
            Width = inspection.Width,
            Height = inspection.Height,
            DetectedUnit = inspection.DetectedUnit,
            UploadedByUserId = CurrentUserId()
        };

        try
        {
            await _unitOfWork.FileRecords.AddAsync(record, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the file record.");
            await _storage.DeleteAsync(storedPath, CancellationToken.None);
            return Fail("The file could not be saved.");
        }

        TempData["FilesWarnings"] = string.Join('\n', inspection.Warnings);
        TempData["FilesSuccess"] = "File uploaded. Confirm units and scale.";
        return RedirectToAction(nameof(Index), new { id = record.Id });
    }

    [HttpPost]
    [Authorize(Roles = OperatorRole)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(
        [Bind(Prefix = "Confirmation")] UnitConfirmationDto confirmation,
        CancellationToken cancellationToken)
    {
        var record = await _unitOfWork.FileRecords.GetByIdAsync(confirmation.FileId, CurrentUserId(), cancellationToken);
        if (record is null)
        {
            return NotFound();
        }

        if (!ModelState.IsValid)
        {
            return Fail("Check the unit, scale and dimensions.", record.Id);
        }

        var resolution = _unitResolver.Resolve(record.Kind, confirmation);
        if (!resolution.IsValid)
        {
            return Fail(resolution.ErrorMessage ?? "The units could not be confirmed.", record.Id);
        }

        record.ConfirmedUnit = resolution.Unit;
        record.ScaleFactor = resolution.ScaleFactor;
        record.UnitsConfirmedAt = DateTime.UtcNow;

        _unitOfWork.FileRecords.Update(record);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        TempData["FilesSuccess"] = resolution.ErrorPercent is null
            ? "Units and scale confirmed."
            : $"Scale confirmed. Error range: ±{resolution.ErrorPercent}%. The result is Unverified.";

        return RedirectToAction(nameof(Index), new { id = record.Id });
    }

    [HttpGet]
    public async Task<IActionResult> Preview(int id, CancellationToken cancellationToken)
    {
        var record = await _unitOfWork.FileRecords.GetByIdAsync(id, CurrentUserId(), cancellationToken);
        if (record is null || record.Kind != FileKind.Image)
        {
            return NotFound();
        }

        var stream = await _storage.OpenReadAsync(record.StoredFilePath, cancellationToken);
        if (stream is null)
        {
            return NotFound();
        }

        var contentType = record.StoredFilePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? "image/png"
            : "image/jpeg";

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(stream, contentType);
    }

    /// <summary>Operations the file can run, with the inputs each one needs, and the latest runs on the file.</summary>
    [HttpGet]
    public async Task<IActionResult> Operations(int id, CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        var record = await _unitOfWork.FileRecords.GetByIdAsync(id, userId, cancellationToken);
        if (record is null)
        {
            return NotFound();
        }

        var operations = record.Kind == FileKind.Dwg
            ? new List<IOperation>()
            : _registry.GetFor(record.Kind).ToList();

        var runs = await _unitOfWork.OperationRuns.GetByFileAsync(record.Id, userId, cancellationToken);

        return Ok(new
        {
            fileId = record.Id,
            canRun = User.IsInRole(OperatorRole) && HasConfirmedUnits(record),
            unitsConfirmed = HasConfirmedUnits(record),
            operations = operations.Select(o => new
            {
                key = o.Key,
                name = o.DisplayName,
                inputs = o.GetInputs(record.Kind).Select(i => new
                {
                    key = i.Key,
                    label = i.Label,
                    type = i.Type.ToString().ToLowerInvariant(),
                    required = i.Required,
                    hint = i.Hint,
                    choices = i.Choices
                })
            }),
            runs = runs.Take(10).Select(r => new
            {
                runId = r.Id,
                operation = _registry.Find(r.Operation)?.DisplayName ?? r.Operation,
                status = r.Status,
                createdAtUtc = r.CreatedAt
            })
        });
    }

    [HttpPost]
    [Authorize(Roles = OperatorRole)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Run([FromBody] OperationRequestDto? request, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return BadRequest(new { error = "The request is empty." });
        }

        var userId = CurrentUserId();
        var record = await _unitOfWork.FileRecords.GetByIdAsync(request.FileId, userId, cancellationToken);
        if (record is null)
        {
            return NotFound();
        }

        var operation = _registry.Find(request.Operation);
        if (operation is null)
        {
            return BadRequest(new { error = "Unknown operation." });
        }

        if (record.Kind == FileKind.Dwg)
        {
            return BadRequest(new { error = "DWG is a closed format. Convert the file to DXF first." });
        }

        if (!operation.SupportedKinds.Contains(record.Kind))
        {
            return BadRequest(new { error = $"{operation.DisplayName} is not available for this file type." });
        }

        if (!HasConfirmedUnits(record))
        {
            return BadRequest(new { error = "Confirm units and scale before running an operation." });
        }

        // Only inputs the operation declares are kept. Anything else in the request is dropped.
        var inputs = operation.GetInputs(record.Kind);
        var supplied = new OperationRequestDto { FileId = record.Id, Operation = operation.Key };

        foreach (var input in inputs)
        {
            if (request.Parameters is not null
                && request.Parameters.TryGetValue(input.Key, out var value)
                && !string.IsNullOrWhiteSpace(value))
            {
                var trimmed = value.Trim();
                if (trimmed.Length > MaxParameterLength)
                {
                    return BadRequest(new { error = $"{input.Label} is too long." });
                }

                supplied.Parameters[input.Key] = trimmed;
            }
        }

        var inputError = CheckInputs(inputs, supplied);
        if (inputError is not null)
        {
            return BadRequest(new { error = inputError });
        }

        var run = new OperationRun
        {
            FileRecordId = record.Id,
            Operation = operation.Key,
            ParametersJson = JsonSerializer.Serialize(supplied.Parameters),
            ConfirmedUnit = record.ConfirmedUnit,
            ScaleFactor = record.ScaleFactor,
            Status = OperationRunStatuses.Queued,
            TrustLevel = TrustLevel.Unverified,
            RunByUserId = userId,
            CreatedAt = DateTime.UtcNow
        };

        try
        {
            await _unitOfWork.OperationRuns.AddAsync(run, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the operation run.");
            return StatusCode(500, new { error = "The run could not be saved." });
        }

        if (!_queue.TryEnqueue(run.Id))
        {
            run.Status = OperationRunStatuses.Failed;
            run.ErrorMessage = "The job queue is full. Try again later.";
            _unitOfWork.OperationRuns.Update(run);
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);
            return StatusCode(503, new { error = run.ErrorMessage });
        }

        return Accepted(new
        {
            runId = run.Id,
            status = run.Status,
            statusUrl = Url.Action(nameof(Status), new { runId = run.Id })
        });
    }

    [HttpPost]
    [Authorize(Roles = OperatorRole)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int runId, CancellationToken cancellationToken)
    {
        var run = await _unitOfWork.OperationRuns.GetByIdAsync(runId, CurrentUserId(), cancellationToken);
        if (run is null)
        {
            return NotFound();
        }

        if (run.Status != OperationRunStatuses.Queued && run.Status != OperationRunStatuses.Running)
        {
            return Conflict(new { error = "The run has already finished." });
        }

        _queue.Cancel(run.Id);
        return Accepted(new { runId = run.Id, status = run.Status });
    }

    [HttpGet]
    public async Task<IActionResult> Status(int runId, CancellationToken cancellationToken)
    {
        var run = await _unitOfWork.OperationRuns.GetByIdAsync(runId, CurrentUserId(), cancellationToken);
        if (run is null)
        {
            return NotFound();
        }

        var finished = run.Status is OperationRunStatuses.Done
            or OperationRunStatuses.Failed
            or OperationRunStatuses.Cancelled;

        OperationResultDto? result = null;
        if (!string.IsNullOrWhiteSpace(run.ResultJson))
        {
            try
            {
                result = JsonSerializer.Deserialize<OperationResultDto>(run.ResultJson);
            }
            catch (JsonException)
            {
                result = null;
            }
        }

        var canDownload = User.IsInRole(OperatorRole)
                          && run.Status == OperationRunStatuses.Done
                          && !string.IsNullOrWhiteSpace(run.OutputFilePath);

        return Ok(new
        {
            runId = run.Id,
            fileId = run.FileRecordId,
            operation = _registry.Find(run.Operation)?.DisplayName ?? run.Operation,
            status = run.Status,
            finished,
            isVerified = run.Status == OperationRunStatuses.Done && run.TrustLevel == TrustLevel.Verified,
            error = run.ErrorMessage,
            result,
            hasOutput = !string.IsNullOrWhiteSpace(run.OutputFilePath),
            downloadUrl = canDownload ? Url.Action(nameof(Download), new { runId = run.Id }) : null,
            viewerUrl = run.Status == OperationRunStatuses.Done
                ? Url.Action("Index", "Viewer", new { id = run.FileRecordId })
                : null,
            convertUrl = run.Status == OperationRunStatuses.Done && User.IsInRole(OperatorRole)
                ? Url.Action("Index", "Convert", new { fileId = run.FileRecordId, runId = run.Id })
                : null
        });
    }

    [HttpGet]
    [Authorize(Roles = OperatorRole)]
    public async Task<IActionResult> Download(int runId, CancellationToken cancellationToken)
    {
        var run = await _unitOfWork.OperationRuns.GetByIdAsync(runId, CurrentUserId(), cancellationToken);
        if (run is null
            || run.Status != OperationRunStatuses.Done
            || string.IsNullOrWhiteSpace(run.OutputFilePath))
        {
            return NotFound();
        }

        var stream = await _storage.OpenReadAsync(run.OutputFilePath, cancellationToken);
        if (stream is null)
        {
            return NotFound();
        }

        byte[] bytes;
        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            bytes = buffer.ToArray();
        }

        // The output is checked against the hash taken when the run finished. A changed file is never served.
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (!string.Equals(hash, run.OutputSha256, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Output of run {RunId} does not match its stored hash.", run.Id);
            return Conflict(new { error = "The stored output has changed since the run finished and cannot be downloaded." });
        }

        var extension = Path.GetExtension(run.OutputFilePath).ToLowerInvariant();
        var baseName = Regex.Replace(
            Path.GetFileNameWithoutExtension(run.FileRecord?.OriginalFileName ?? "output"),
            @"[^A-Za-z0-9_.\- ]+",
            "_");
        if (baseName.Length == 0)
        {
            baseName = "output";
        }

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(bytes, ContentTypeFor(extension), $"{baseName}-{run.Operation}{extension}");
    }

    private IActionResult Fail(string message, int? id = null)
    {
        TempData["FilesError"] = message;
        return RedirectToAction(nameof(Index), new { id });
    }

    private int CurrentUserId() =>
        int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private bool HasConfirmedUnits(FileRecord record)
    {
        if (!record.IsUnitsConfirmed)
        {
            return false;
        }

        if (record.Kind == FileKind.Image)
        {
            return record.ScaleFactor is > 0;
        }

        return record.ConfirmedUnit is not null
               && _unitResolver.TryGetMillimetersPerUnit(record.ConfirmedUnit, out var millimeters)
               && millimeters > 0;
    }

    private static string? CheckInputs(IReadOnlyList<OperationInputSpec> inputs, OperationRequestDto request)
    {
        foreach (var input in inputs)
        {
            var text = request.GetString(input.Key);

            if (text is null)
            {
                if (input.Required)
                {
                    return $"{input.Label} is required.";
                }

                continue;
            }

            if (input.Type == OperationInputType.Number
                && (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    || !double.IsFinite(number)
                    || number <= 0))
            {
                return $"{input.Label} must be a number greater than zero.";
            }

            if (input.Type == OperationInputType.Choice
                && !input.Choices.Contains(text, StringComparer.OrdinalIgnoreCase))
            {
                return $"{input.Label} must be one of: {string.Join(", ", input.Choices)}.";
            }
        }

        return null;
    }

    private static string ContentTypeFor(string extension) => extension switch
    {
        ".dxf" => "application/dxf",
        ".dwg" => "application/acad",
        ".zip" => "application/zip",
        ".pdf" => "application/pdf",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".csv" => "text/csv",
        _ => "application/octet-stream"
    };

    private static string ExtensionFor(FileKind kind, string originalName)
    {
        var extension = Path.GetExtension(originalName).ToLowerInvariant();

        return kind switch
        {
            FileKind.Dxf => ".dxf",
            FileKind.Dwg => ".dwg",
            FileKind.Pdf => ".pdf",
            _ => extension == ".png" ? ".png" : ".jpg"
        };
    }

    private static FileSummaryDto ToSummary(FileRecord record) => new()
    {
        Id = record.Id,
        FileName = record.OriginalFileName,
        Kind = record.Kind.ToString(),
        TypeLabel = record.Kind switch
        {
            FileKind.Dxf => "2D drawing (DXF)",
            FileKind.Dwg => "2D drawing (DWG)",
            FileKind.Image => "Image",
            FileKind.Pdf => "PDF document",
            _ => "Unknown"
        },
        FileSizeBytes = record.FileSizeBytes,
        EntityCount = record.EntityCount,
        LayerCount = record.LayerCount,
        Width = record.Width,
        Height = record.Height,
        DetectedUnit = record.DetectedUnit,
        ConfirmedUnit = record.ConfirmedUnit,
        ScaleFactor = record.ScaleFactor,
        IsUnitsConfirmed = record.IsUnitsConfirmed,
        IsVerified = record.TrustLevel == TrustLevel.Verified
    };
}