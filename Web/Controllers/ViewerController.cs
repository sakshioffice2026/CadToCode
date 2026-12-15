using System.Security.Claims;
using System.Text.Json;
using CadToCode.Business.Geometry;
using CadToCode.Business.Interfaces;
using CadToCode.Business.Viewer;
using CadToCode.Database.Enums;
using CadToCode.Repositories.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Web.Models;

namespace Web.Controllers;

[Authorize]
public sealed class ViewerController : Controller
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IFileStorageService _storage;
    private readonly DxfDocumentReader _reader;
    private readonly IUnitResolver _unitResolver;
    private readonly ViewerSceneBuilder _sceneBuilder;

    public ViewerController(
        IUnitOfWork unitOfWork,
        IFileStorageService storage,
        DxfDocumentReader reader,
        IUnitResolver unitResolver)
    {
        _unitOfWork = unitOfWork;
        _storage = storage;
        _reader = reader;
        _unitResolver = unitResolver;
        _sceneBuilder = new ViewerSceneBuilder();
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        int id,
        CancellationToken cancellationToken)
    {
        var file = await _unitOfWork.FileRecords.GetByIdAsync(
            id,
            CurrentUserId(),
            cancellationToken);

        if (file is null)
        {
            return NotFound();
        }

        var model = new ViewerViewModel
        {
            FileId = file.Id,
            FileName = file.OriginalFileName,
            FileKind = file.Kind.ToString(),
            ConfirmedUnit = file.ConfirmedUnit,
            ScaleFactor = file.ScaleFactor,
            IsUnitsConfirmed = file.IsUnitsConfirmed,
            IsVerified = file.TrustLevel == TrustLevel.Verified
        };

        if (file.Kind == FileKind.Dwg)
        {
            model.ErrorMessage =
                "DWG preview is not available directly. Convert the drawing to DXF first.";

            return View(model);
        }

        if (file.Kind != FileKind.Dxf)
        {
            model.ErrorMessage =
                "The viewer currently supports DXF drawings only.";

            return View(model);
        }

        if (!file.IsUnitsConfirmed ||
            string.IsNullOrWhiteSpace(file.ConfirmedUnit) ||
            !_unitResolver.TryGetMillimetersPerUnit(
                file.ConfirmedUnit,
                out var millimetersPerUnit) ||
            millimetersPerUnit <= 0)
        {
            model.ErrorMessage =
                "Confirm the drawing units before opening it in the viewer.";

            return View(model);
        }

        var stream = await _storage.OpenReadAsync(
            file.StoredFilePath,
            cancellationToken);

        if (stream is null)
        {
            model.ErrorMessage = "The stored drawing could not be found.";
            return View(model);
        }

        try
        {
            CadDocument document;

            await using (stream)
            {
                document = await _reader.ReadAsync(
                    stream,
                    millimetersPerUnit,
                    cancellationToken);
            }

            if (document.Entities.Count == 0)
            {
                model.ErrorMessage =
                    "The drawing contains no supported geometry to display.";

                return View(model);
            }

            var scene = _sceneBuilder.Build(document);

            model.SceneJson = JsonSerializer.Serialize(scene);

            if (document.Warnings.Count > 0)
            {
                model.WarningMessage = string.Join(" ", document.Warnings);
            }

            return View(model);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException ex)
        {
            model.ErrorMessage = ex.Message;
            return View(model);
        }
        catch (Exception)
        {
            model.ErrorMessage =
                "The drawing could not be loaded. Check that the DXF file is valid.";

            return View(model);
        }
    }

    private int CurrentUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);

        return int.TryParse(claim, out var userId)
            ? userId
            : throw new UnauthorizedAccessException();
    }
}