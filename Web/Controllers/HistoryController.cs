using CadToCode.Business.History;
using CadToCode.Database.Entities;
using CadToCode.Database.Enums;
using CadToCode.Models.Dtos;
using CadToCode.Repositories.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using Web.Models;

namespace Web.Controllers;

[Authorize]
public class HistoryController : Controller
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IHashChainService _hashChain;

    public HistoryController(
        IUnitOfWork unitOfWork,
        IHashChainService hashChain)
    {
        _unitOfWork = unitOfWork;
        _hashChain = hashChain;
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();

        var runs = await _unitOfWork.OperationRuns.GetRecentAsync(
            userId,
            take: 100,
            cancellationToken);

        var integrity = await _hashChain.VerifyAsync(cancellationToken);

        var model = new HistoryViewModel
        {
            Integrity = integrity,
            Entries = runs.Select(run => new HistoryEntryDto
            {
                Id = run.Id,
                CreatedAtUtc = run.CreatedAt,
                FileId = run.FileRecordId,
                FileName = run.FileRecord?.OriginalFileName ?? "Unknown file",
                Operation = run.Operation,
                Status = run.Status,
                IsVerified = run.Status == OperationRunStatuses.Done
                             && run.TrustLevel == TrustLevel.Verified,
                ErrorMessage = run.ErrorMessage,
                Hash = run.EntryHash,
                PreviousHash = run.PreviousHash,
                HasOutput = !string.IsNullOrWhiteSpace(run.OutputFilePath),
                ParametersJson = run.ParametersJson
            }).ToList()
        };

        return View(model);
    }

    private int CurrentUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);

        return int.TryParse(claim, out var userId)
            ? userId
            : throw new UnauthorizedAccessException();
    }
}