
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
using Web.Models;

namespace Web.Controllers;

[Authorize]
public sealed class ConvertController : Controller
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
    [Authorize(Roles = OperatorRole)]
    public async Task<IActionResult> Index(
        int fileId,
        int? runId,
        CancellationToken cancellationToken)
    {
        if (fileId <= 0)
        {
            return RedirectToAction("Index", "Files");
        }

        var userId = GetCurrentUserId();

        if (userId is null)
        {
            return Forbid();
        }

        var file = await _unitOfWork.FileRecords.GetByIdAsync(
            fileId,
            userId.Value,
            cancellationToken);

        if (file is null)
        {
            return NotFound();
        }

        var model = new ConvertViewModel
        {
            FileId = file.Id,
            FileName = file.OriginalFileName,
            SourceKind = file.Kind.ToString(),
            Targets = _converters.GetTargets(file.Kind)
                .Select(target => new ConversionTargetViewModel
                {
                    Value = target,
                    Label = target.Label()
                })
                .ToList(),
            ErrorMessage = TempData["ConvertError"] as string,
            SuccessMessage = TempData["ConvertSuccess"] as string
        };

        if (runId is > 0)
        {
            var run = await _unitOfWork.OperationRuns.GetByIdAsync(
                runId.Value,
                userId.Value,
                cancellationToken);

            if (run is not null
                && run.FileRecordId == file.Id
                && run.Operation == ConversionOperation)
            {
                model.ActiveRunId = run.Id;
                model.StatusUrl = Url.Action(
                    "Status",
                    "Files",
                    new { runId = run.Id });
                model.CancelUrl = Url.Action(
                    "Cancel",
                    "Files",
                    new { runId = run.Id });
            }
        }

        return View(model);
    }

    [HttpPost]
    [Authorize(Roles = OperatorRole)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Start(
    int fileId,
    string? targetFormat,
    CancellationToken cancellationToken)
    {
        if (fileId <= 0)
        {
            return BadRequest();
        }

        var userId = GetCurrentUserId();

        if (userId is null)
        {
            return Forbid();
        }

        var file = await _unitOfWork.FileRecords.GetByIdAsync(
            fileId,
            userId.Value,
            cancellationToken);

        if (file is null)
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(targetFormat)
            || !Enum.TryParse<TargetFormat>(
                targetFormat,
                true,
                out var target)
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
        else if (!string.IsNullOrWhiteSpace(file.ConfirmedUnit)
                 && _unitResolver.TryGetMillimetersPerUnit(
                     file.ConfirmedUnit,
                     out var resolvedUnit))
        {
            millimetersPerUnit = resolvedUnit;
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

        if (!string.IsNullOrWhiteSpace(validationError))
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
            RunByUserId = userId.Value,
            CreatedAt = DateTime.UtcNow
        };

        try
        {
            await _unitOfWork.OperationRuns.AddAsync(
                run,
                cancellationToken);

            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Could not save conversion job for file {FileId}.",
                fileId);

            return Fail(
                "The conversion job could not be saved. Please try again.",
                fileId);
        }

        if (!_queue.TryEnqueue(run.Id))
        {
            run.Status = OperationRunStatuses.Failed;
            run.ErrorMessage =
                "The job queue is full. Please try again later.";

            _unitOfWork.OperationRuns.Update(run);

            try
            {
                await _unitOfWork.SaveChangesAsync(
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Could not update rejected conversion job {RunId}.",
                    run.Id);
            }

            return Fail(
                "The job queue is full. Please try again later.",
                fileId);
        }

        TempData["ConvertSuccess"] = "Conversion queued.";

        return RedirectToAction(
            nameof(Index),
            new { fileId, runId = run.Id });
    }
    private IActionResult Fail(string message, int fileId)
    {
        TempData["ConvertError"] = message;

        return RedirectToAction(
            nameof(Index),
            new { fileId });
    }

    private int? GetCurrentUserId()
    {
        var value = User.FindFirstValue(
            ClaimTypes.NameIdentifier);

        return int.TryParse(value, out var userId)
            ? userId
            : null;
    }
}
