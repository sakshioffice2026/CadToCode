using System.Security.Claims;
using CadToCode.Business.Interfaces;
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

    private readonly IUnitOfWork _unitOfWork;
    private readonly IFileStorageService _storage;
    private readonly IFileInspector _inspector;
    private readonly IUnitResolver _unitResolver;
    private readonly UploadOptions _options;
    private readonly ILogger<FilesController> _logger;

    public FilesController(
        IUnitOfWork unitOfWork,
        IFileStorageService storage,
        IFileInspector inspector,
        IUnitResolver unitResolver,
        IOptions<UploadOptions> options,
        ILogger<FilesController> logger)
    {
        _unitOfWork = unitOfWork;
        _storage = storage;
        _inspector = inspector;
        _unitResolver = unitResolver;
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

    private IActionResult Fail(string message, int? id = null)
    {
        TempData["FilesError"] = message;
        return RedirectToAction(nameof(Index), new { id });
    }

    private int CurrentUserId() =>
        int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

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