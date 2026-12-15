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
}