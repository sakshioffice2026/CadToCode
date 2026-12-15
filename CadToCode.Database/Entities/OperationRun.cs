using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using CadToCode.Database.Enums;

namespace CadToCode.Database.Entities;

[Table("OperationRuns")]
public class OperationRun
{
    [Key, Column("Id")]
    public int Id { get; set; }

    [Column("FileRecordId")]
    public int FileRecordId { get; set; }

    [Required, MaxLength(80), Column("Operation")]
    public string Operation { get; set; } = string.Empty;

    [Column("ParametersJson", TypeName = "longtext")]
    public string ParametersJson { get; set; } = "{}";

    [MaxLength(20), Column("ConfirmedUnit")]
    public string? ConfirmedUnit { get; set; }

    [Column("ScaleFactor", TypeName = "decimal(18,8)")]
    public decimal? ScaleFactor { get; set; }

    [Required, MaxLength(20), Column("Status")]
    public string Status { get; set; } = OperationRunStatuses.Queued;

    [Column("TrustLevel")]
    public TrustLevel TrustLevel { get; set; } = TrustLevel.Unverified;

    [MaxLength(1000), Column("ErrorMessage")]
    public string? ErrorMessage { get; set; }

    [Column("ResultJson", TypeName = "longtext")]
    public string? ResultJson { get; set; }

    [MaxLength(500), Column("OutputFilePath")]
    public string? OutputFilePath { get; set; }

    [MaxLength(64), Column("OutputSha256")]
    public string? OutputSha256 { get; set; }

    [Required, MaxLength(64), Column("PreviousHash")]
    public string PreviousHash { get; set; } = OperationRunStatuses.GenesisHash;

    [MaxLength(64), Column("EntryHash")]
    public string? EntryHash { get; set; }

    [Column("RunByUserId")]
    public int RunByUserId { get; set; }

    [Column("CreatedAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [Column("StartedAt")]
    public DateTime? StartedAt { get; set; }

    [Column("CompletedAt")]
    public DateTime? CompletedAt { get; set; }

    [ForeignKey(nameof(FileRecordId))]
    public FileRecord? FileRecord { get; set; }

    [ForeignKey(nameof(RunByUserId))]
    public User? RunBy { get; set; }
}

public static class OperationRunStatuses
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Done = "Done";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";

    /// <summary>Previous hash of the first entry in the chain: 64 zeros.</summary>
    public static readonly string GenesisHash = new('0', 64);
}
