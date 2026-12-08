using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CadToCode.Database.Entities;

[Table("fabrication_rules")]
public class FabricationRule
{
    [Key, Column("id")]
    public int Id { get; set; }

    [Required, MaxLength(10), Column("drawing_code")]
    public string DrawingCode { get; set; } = string.Empty;

    [Required, MaxLength(100), Column("rule_key")]
    public string RuleKey { get; set; } = string.Empty;

    [Column("rule_value", TypeName = "decimal(18,4)")]
    public decimal? RuleValue { get; set; }

    [MaxLength(255), Column("text_value")]
    public string? TextValue { get; set; }

    [MaxLength(20), Column("unit")]
    public string? Unit { get; set; }

    [MaxLength(255), Column("description")]
    public string? Description { get; set; }

    [Column("is_verified")]
    public bool IsVerified { get; set; }

    [Column("updated_at")]
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}