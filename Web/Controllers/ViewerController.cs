using System.Security.Claims;
using System.Text.Json;
using CadToCode.Business.Conversion;
using CadToCode.Business.Geometry;
using CadToCode.Business.Interfaces;
using CadToCode.Business.Viewer;
using CadToCode.Database.Entities;
using CadToCode.Database.Enums;
using CadToCode.Models.Enums;
using CadToCode.Repositories.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Web.Models;

namespace Web.Controllers;

[Authorize]
public sealed class ViewerController : Controller
{
    private const string OperatorRole = "Operator";

    private const SnapModes AllowedSnapModes =
        SnapModes.Endpoint | SnapModes.Midpoint | SnapModes.Center | SnapModes.Intersection;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IFileStorageService _storage;
    private readonly DxfDocumentReader _reader;
    private readonly IUnitResolver _unitResolver;
    private readonly IConverterRegistry _converters;
    private readonly ViewerSessionCache _sessions;

    public ViewerController(
        IUnitOfWork unitOfWork,
        IFileStorageService storage,
        DxfDocumentReader reader,
        IUnitResolver unitResolver,
        IConverterRegistry converters,
        ViewerSessionCache sessions)
    {
        _unitOfWork = unitOfWork;
        _storage = storage;
        _reader = reader;
        _unitResolver = unitResolver;
        _converters = converters;
        _sessions = sessions;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        int id,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        if (id <= 0)
        {
            TempData["FilesSuccess"] = "Choose a file, then open it in the viewer.";
            return RedirectToAction("Index", "Files");
        }

        var file = await _unitOfWork.FileRecords.GetByIdAsync(
            id,
            CurrentUserId(),
            cancellationToken);

        if (file is null)
        {
            return NotFound();
        }

        var canConvert = User.IsInRole(OperatorRole);

        var model = new ViewerViewModel
        {
            FileId = file.Id,
            FileName = file.OriginalFileName,
            FileKind = file.Kind.ToString(),
            ConfirmedUnit = file.ConfirmedUnit,
            ScaleFactor = file.ScaleFactor,
            IsUnitsConfirmed = file.IsUnitsConfirmed,

            // Images and traces are never Verified, whatever the stored value says.
            IsVerified = file.Kind == FileKind.Dxf && file.TrustLevel == TrustLevel.Verified,
            EntityCount = file.EntityCount ?? 0,
            CanConvert = canConvert,
            ExportTargets = canConvert
                ? _converters.GetTargets(file.Kind)
                    .Select(target => new ConversionTargetViewModel
                    {
                        Value = target,
                        Label = target.Label()
                    })
                    .ToList()
                : Array.Empty<ConversionTargetViewModel>()
        };

        if (file.Kind == FileKind.Dwg)
        {
            model.ErrorMessage =
                "DWG preview is not available directly. Convert the drawing to DXF first.";

            return View(model);
        }

        if (file.Kind == FileKind.Image)
        {
            model.Mode = "Image";
            model.ImageUrl = Url.Action(nameof(Image), new { id = file.Id });
            model.ImageWidth = file.Width is > 0 ? (int)Math.Round(file.Width.Value) : null;
            model.ImageHeight = file.Height is > 0 ? (int)Math.Round(file.Height.Value) : null;

            return View(model);
        }

        if (file.Kind != FileKind.Dxf && file.Kind != FileKind.Pdf)
        {
            model.ErrorMessage =
                "The viewer supports DXF drawings, PDF pages and images.";

            return View(model);
        }

        if (file.Kind == FileKind.Dxf && !TryGetMillimetersPerUnit(file, out _))
        {
            model.ErrorMessage =
                "Confirm the drawing units before opening it in the viewer.";

            return View(model);
        }

        try
        {
            ViewerSession session;

            if (file.Kind == FileKind.Pdf)
            {
                var bytes = await ReadBytesAsync(file, cancellationToken);

                if (bytes is null)
                {
                    model.ErrorMessage = "The stored drawing could not be found.";
                    return View(model);
                }

                var pageCount = PdfPageReader.CountPages(bytes);

                if (pageCount < 1)
                {
                    model.ErrorMessage = "The PDF has no pages.";
                    return View(model);
                }

                page = Math.Clamp(page, 1, pageCount);

                model.Mode = "Pdf";
                model.PageNumber = page;
                model.PageCount = pageCount;

                session = await _sessions.GetOrLoadAsync(
                    SessionKey(file, page, 1d),
                    _ => Task.FromResult(PdfPageReader.Read(bytes, page)),
                    cancellationToken);
            }
            else
            {
                TryGetMillimetersPerUnit(file, out var millimetersPerUnit);

                session = await _sessions.GetOrLoadAsync(
                    SessionKey(file, 1, millimetersPerUnit),
                    token => ReadDxfAsync(file, millimetersPerUnit, token),
                    cancellationToken);
            }

            if (session.Scene.EntityCount == 0)
            {
                model.ErrorMessage =
                    "The drawing contains no supported geometry to display.";

                return View(model);
            }

            model.EntityCount = session.Scene.EntityCount;
            model.IsLarge = session.IsLarge;
            model.SceneJson = JsonSerializer.Serialize(
                session.IsLarge ? session.Summary : session.Scene);
            model.ViewportUrl = Url.Action(nameof(Viewport), new { id = file.Id, page });
            model.SnapUrl = Url.Action(nameof(Snap), new { id = file.Id, page });

            if (session.Document.Warnings.Count > 0)
            {
                model.WarningMessage = string.Join(" ", session.Document.Warnings);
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
            model.ErrorMessage = file.Kind == FileKind.Pdf
                ? "The PDF could not be loaded. It may be damaged or encrypted."
                : "The drawing could not be loaded. Check that the DXF file is valid.";

            return View(model);
        }
    }

    /// <summary>Geometry that intersects the visible area. Used for drawings above about 50,000 entities.</summary>
    [HttpGet]
    public async Task<IActionResult> Viewport(
        int id,
        double minX,
        double minY,
        double maxX,
        double maxY,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        if (!new[] { minX, minY, maxX, maxY }.All(double.IsFinite)
            || minX > maxX
            || minY > maxY)
        {
            return BadRequest(new { error = "The view bounds are not valid." });
        }

        var session = await TryGetSessionAsync(id, page, cancellationToken);

        if (session is null)
        {
            return NotFound();
        }

        var result = session.Query(new ViewerBounds(minX, minY, maxX, maxY));

        return Ok(new
        {
            primitives = result.Primitives,
            truncated = result.Truncated,
            total = session.Scene.EntityCount
        });
    }

    /// <summary>Nearest snap point (endpoint, midpoint, centre or intersection) to a cursor position in millimetres.</summary>
    [HttpGet]
    public async Task<IActionResult> Snap(
        int id,
        double x,
        double y,
        double tolerance,
        string? modes,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(x)
            || !double.IsFinite(y)
            || !double.IsFinite(tolerance)
            || tolerance <= 0)
        {
            return BadRequest(new { error = "The snap request is not valid." });
        }

        var session = await TryGetSessionAsync(id, page, cancellationToken);

        if (session is null)
        {
            return NotFound();
        }

        var bounds = session.Scene.Bounds;
        var limit = Math.Max(Math.Max(bounds.Width, bounds.Height) * 0.05, 1e-6);
        tolerance = Math.Min(tolerance, limit);

        var snap = session.FindSnap(new Point2(x, y), tolerance, ParseModes(modes));

        if (snap is null)
        {
            return Ok(new { found = false });
        }

        return Ok(new
        {
            found = true,
            x = snap.Point.X,
            y = snap.Point.Y,
            kind = snap.Kind.ToString().ToLowerInvariant(),
            layer = snap.Layer,
            distance = snap.Distance
        });
    }

    [HttpGet]
    public async Task<IActionResult> Image(int id, CancellationToken cancellationToken)
    {
        var file = await _unitOfWork.FileRecords.GetByIdAsync(
            id,
            CurrentUserId(),
            cancellationToken);

        if (file is null || file.Kind != FileKind.Image)
        {
            return NotFound();
        }

        var stream = await _storage.OpenReadAsync(file.StoredFilePath, cancellationToken);

        if (stream is null)
        {
            return NotFound();
        }

        var contentType = file.StoredFilePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? "image/png"
            : "image/jpeg";

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(stream, contentType);
    }

    private async Task<ViewerSession?> TryGetSessionAsync(
        int id,
        int page,
        CancellationToken cancellationToken)
    {
        var file = await _unitOfWork.FileRecords.GetByIdAsync(
            id,
            CurrentUserId(),
            cancellationToken);

        if (file is null)
        {
            return null;
        }

        try
        {
            if (file.Kind == FileKind.Dxf && TryGetMillimetersPerUnit(file, out var millimetersPerUnit))
            {
                return await _sessions.GetOrLoadAsync(
                    SessionKey(file, 1, millimetersPerUnit),
                    token => ReadDxfAsync(file, millimetersPerUnit, token),
                    cancellationToken);
            }

            if (file.Kind == FileKind.Pdf && page >= 1)
            {
                return await _sessions.GetOrLoadAsync(
                    SessionKey(file, page, 1d),
                    async token =>
                    {
                        var bytes = await ReadBytesAsync(file, token)
                                    ?? throw new InvalidOperationException(
                                        "The stored drawing could not be found.");

                        return PdfPageReader.Read(bytes, page);
                    },
                    cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }

        return null;
    }

    private bool TryGetMillimetersPerUnit(FileRecord file, out double millimetersPerUnit)
    {
        millimetersPerUnit = 0;

        return file.IsUnitsConfirmed
               && !string.IsNullOrWhiteSpace(file.ConfirmedUnit)
               && _unitResolver.TryGetMillimetersPerUnit(file.ConfirmedUnit, out millimetersPerUnit)
               && millimetersPerUnit > 0;
    }

    private async Task<CadDocument> ReadDxfAsync(
        FileRecord file,
        double millimetersPerUnit,
        CancellationToken cancellationToken)
    {
        var stream = await _storage.OpenReadAsync(file.StoredFilePath, cancellationToken)
                     ?? throw new InvalidOperationException("The stored drawing could not be found.");

        await using (stream)
        {
            return await _reader.ReadAsync(stream, millimetersPerUnit, cancellationToken);
        }
    }

    private async Task<byte[]?> ReadBytesAsync(
        FileRecord file,
        CancellationToken cancellationToken)
    {
        var stream = await _storage.OpenReadAsync(file.StoredFilePath, cancellationToken);

        if (stream is null)
        {
            return null;
        }

        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            return buffer.ToArray();
        }
    }

    private static string SessionKey(FileRecord file, int page, double millimetersPerUnit) =>
        $"{file.Id}|{file.StoredFilePath}|{file.UnitsConfirmedAt:O}|{millimetersPerUnit:R}|{page}";

    private static SnapModes ParseModes(string? modes)
    {
        var result = SnapModes.None;

        foreach (var part in (modes ?? string.Empty).Split(
                     ',',
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Enum.TryParse<SnapModes>(part, true, out var mode))
            {
                result |= mode;
            }
        }

        result &= AllowedSnapModes;

        return result == SnapModes.None ? AllowedSnapModes : result;
    }

    private int CurrentUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);

        return int.TryParse(claim, out var userId)
            ? userId
            : throw new UnauthorizedAccessException();
    }
}