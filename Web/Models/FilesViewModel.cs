using CadToCode.Models.Dtos;

namespace Web.Models;

public class FilesViewModel
{
    public FileSummaryDto? Current { get; set; }
    public List<FileSummaryDto> Recent { get; set; } = new();
    public UnitConfirmationDto Confirmation { get; set; } = new();
    public bool CanUpload { get; set; }
    public int MaxFileSizeMb { get; set; } = 20;
    public string[] AllowedExtensions { get; set; } = Array.Empty<string>();
    public string? ErrorMessage { get; set; }
    public string? SuccessMessage { get; set; }

    public string AcceptAttribute => string.Join(",", AllowedExtensions.Distinct(StringComparer.OrdinalIgnoreCase));
}