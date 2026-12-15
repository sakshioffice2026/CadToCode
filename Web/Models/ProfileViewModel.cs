using System.ComponentModel.DataAnnotations;

namespace Web.Models;

public sealed class ProfileViewModel
{
    public int Id { get; set; }

    [Required]
    [StringLength(100)]
    [Display(Name = "Full name")]
    public string FullName { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    [StringLength(256)]
    public string Email { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    public DateTime? CreatedAtUtc { get; set; }

    [StringLength(100)]
    [Display(Name = "New password")]
    [DataType(DataType.Password)]
    public string? NewPassword { get; set; }

    [DataType(DataType.Password)]
    [Display(Name = "Confirm new password")]
    [Compare(nameof(NewPassword), ErrorMessage = "The passwords do not match.")]
    public string? ConfirmNewPassword { get; set; }

    public string? SuccessMessage { get; set; }

    public string? ErrorMessage { get; set; }
}