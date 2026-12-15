using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using CadToCode.Database.Enums;

namespace CadToCode.Database.Entities;

[Table("FileRecords")]
public class FileRecord
{
    [Key, Column("Id")]
    public int Id { get; set; }

    [Required, MaxLength(260), Column("OriginalFileName")]
    public string OriginalFileName { get; set; } = string.Empty;

    [Required, MaxLength(500), Column("StoredFilePath")]
    public string StoredFilePath { get; set; } = string.Empty;

    [Column("Kind")]
    public FileKind Kind { get; set; } = FileKind.Unknown;

    [Column("TrustLevel")]
    public TrustLevel TrustLevel { get; set; } = TrustLevel.Unverified;

    [Column("FileSizeBytes")]
    public long FileSizeBytes { get; set; }

    [Column("EntityCount")]
    public int? EntityCount { get; set; }

    [Column("LayerCount")]
    public int? LayerCount { get; set; }

    [Column("Width")]
    public double? Width { get; set; }

    [Column("Height")]
    public double? Height { get; set; }

    [MaxLength(20), Column("DetectedUnit")]
    public string? DetectedUnit { get; set; }

    [MaxLength(20), Column("ConfirmedUnit")]
    public string? ConfirmedUnit { get; set; }

    [Column("ScaleFactor", TypeName = "decimal(18,8)")]
    public decimal? ScaleFactor { get; set; }

    [Column("UnitsConfirmedAt")]
    public DateTime? UnitsConfirmedAt { get; set; }

    [Column("UploadedByUserId")]
    public int UploadedByUserId { get; set; }

    [Column("UploadedAt")]
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;

    [ForeignKey(nameof(UploadedByUserId))]
    public User? UploadedBy { get; set; }

    [NotMapped]
    public bool IsUnitsConfirmed => UnitsConfirmedAt.HasValue;
}
