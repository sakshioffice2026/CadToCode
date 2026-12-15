using CadToCode.Models.Dtos;

namespace Web.Models;

public class HistoryViewModel
{
    public List<HistoryEntryDto> Entries { get; set; } = new();

    public ChainIntegrityDto Integrity { get; set; } = new();

    public string? ErrorMessage { get; set; }

    public string? SuccessMessage { get; set; }
}