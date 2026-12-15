using System.Security.Claims;
using System.Text.Json;
using CadToCode.Business.Conversion;
using CadToCode.Business.Interfaces;
using CadToCode.Business.Jobs;
using CadToCode.Database.Entities;
using CadToCode.Database.Enums;
using CadToCode.Models.Enums;
using CadToCode.Repositories.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Web.Controllers;

[Authorize]
public class ConvertController : Controller
{
    private const string OperatorRole = "Operator";
    private const string ConversionOperation = "conversion";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IConverterRegistry _converters;
    private readonly IUnitResolver _unitResolver;
    private readonly IJobQueue _queue;
    private readonly ILogger<ConvertController> _logger;

    public ConvertController(
        IUnitOfWork unitOfWork,
        IConverterRegistry converters,
        IUnitResolver unitResolver,
        IJobQueue queue,
        ILogger<ConvertController> logger)
    {
        _unitOfWork = unitOfWork;
        _converters = converters;
        _unitResolver = unitResolver;
        _queue = queue;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        int fileId,
        CancellationToken cancellationToken)
    {
        var file = await _unitOfWork.FileRecords.GetByIdAsync(
            fileId,
            CurrentUserId(),
            cancellationToken);

        if (file is null)
        {
            return NotFound();
        }

        if (!User.IsInRole(OperatorRole))
        {
            return Forbid();
        }

        var targets = _converters.GetTargets(file.Kind);

        ViewBag.FileId = file.Id;
        ViewBag.FileName = file.OriginalFileName;
        ViewBag.SourceKind = file.Kind.ToString();
        ViewBag.Targets = targets
            .Select(target => new
            {
                Value = target.ToString(),
                Label = target.Label()
            })
            .ToList();
        ViewBag.ErrorMessage = TempData["ConvertError"] as string;
        ViewBag.SuccessMessage = TempData["ConvertSuccess"] as string;

        return View();
    }

    [HttpPost]
    [Authorize(Roles = OperatorRole)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Start(
        int fileId,
        string? targetFormat,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();

        var file = await _unitOfWork.FileRecords.GetByIdAsync(
            fileId,
            userId,
            cancellationToken);

        if (file is null)
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(targetFormat)
            || !Enum.TryParse<TargetFormat>(targetFormat, true, out var target)
            || !Enum.IsDefined(target))
        {
            return Fail("Choose a valid output format.", fileId);
        }

        double millimetersPerUnit;

        if (file.Kind == FileKind.Image)
        {
            millimetersPerUnit = file.ScaleFactor is > 0
                ? (double)file.ScaleFactor.Value
                : 0;
        }
        else if (file.ConfirmedUnit is not null)
        {
            _unitResolver.TryGetMillimetersPerUnit(
                file.ConfirmedUnit,
                out millimetersPerUnit);
        }
        else
        {
            millimetersPerUnit = 0;
        }

        var context = new ConversionContext(file, target)
        {
            MillimetersPerUnit = millimetersPerUnit
        };

        var validationError = _converters.CheckRequest(context);

        if (validationError is not null)
        {
            return Fail(validationError, fileId);
        }

        var run = new OperationRun
        {
            FileRecordId = file.Id,
            Operation = ConversionOperation,
            ParametersJson = JsonSerializer.Serialize(
                new Dictionary<string, string>
                {
                    ["targetFormat"] = target.ToString()
                }),
            ConfirmedUnit = file.ConfirmedUnit,
            ScaleFactor = file.ScaleFactor,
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
            _logger.LogError(ex, "Could not save conversion job for file {FileId}.", fileId);
            return Fail("The conversion job could not be saved.", fileId);
        }

        if (!_queue.TryEnqueue(run.Id))
        {
            run.Status = OperationRunStatuses.Failed;
            run.ErrorMessage = "The job queue is full. Try again later.";

            _unitOfWork.OperationRuns.Update(run);
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);

            return Fail(run.ErrorMessage, fileId);
        }

        TempData["ConvertSuccess"] = "Conversion queued.";
        return RedirectToAction(nameof(Index), new { fileId });
    }

    private IActionResult Fail(string message, int fileId)
    {
        TempData["ConvertError"] = message;
        return RedirectToAction(nameof(Index), new { fileId });
    }

    private int CurrentUserId() =>
        int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
}