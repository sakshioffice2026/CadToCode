namespace CadToCode.Models.Dtos;

public class HistoryEntryDto
{
    public int Id { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int FileId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string Operation { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public bool IsVerified { get; set; }
    public string? ErrorMessage { get; set; }
    public string? Hash { get; set; }
    public string PreviousHash { get; set; } = string.Empty;
    public bool HasOutput { get; set; }
    public string ParametersJson { get; set; } = "{}";
}

public class ChainIntegrityDto
{
    public bool IsIntact { get; set; } = true;
    public int CheckedEntries { get; set; }

    /// <summary>Id of the first entry that does not match its stored hash or its link to the previous entry.</summary>
    public int? FirstBrokenEntryId { get; set; }

    public string Message { get; set; } = string.Empty;
}
