namespace Web.Models;

public sealed class ViewerViewModel
{
    public int FileId { get; set; }

    public string FileName { get; set; } = string.Empty;

    public string FileKind { get; set; } = string.Empty;

    public string? ConfirmedUnit { get; set; }

    public decimal? ScaleFactor { get; set; }

    public bool IsUnitsConfirmed { get; set; }

    public bool IsVerified { get; set; }

    public string SceneJson { get; set; } = "{}";

    public string? ErrorMessage { get; set; }

    public string? WarningMessage { get; set; }

    /// <summary>Drawing, Image or Pdf. Decides which renderer the page starts.</summary>
    public string Mode { get; set; } = "Drawing";

    /// <summary>True above about 50,000 entities. The page then loads geometry per viewport.</summary>
    public bool IsLarge { get; set; }

    public int EntityCount { get; set; }

    public int PageNumber { get; set; } = 1;

    public int PageCount { get; set; } = 1;

    public int? ImageWidth { get; set; }

    public int? ImageHeight { get; set; }

    public string? ViewportUrl { get; set; }

    public string? SnapUrl { get; set; }

    public string? ImageUrl { get; set; }

    public bool CanConvert { get; set; }

    public IReadOnlyList<ConversionTargetViewModel> ExportTargets { get; set; } =
        Array.Empty<ConversionTargetViewModel>();
}