using System.ComponentModel.DataAnnotations;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Input model for routing a commercial pricing or scheduling change to Office Administration (FR-02.2).
/// </summary>
public class CommercialApprovalRequestInput
{
    [Required]
    public int PropertyId { get; set; }

    public ServiceCategory ServiceCategory { get; set; } = ServiceCategory.Mowing;

    [Required(ErrorMessage = "Please describe the commercial pricing or scheduling change requested.")]
    [StringLength(900, ErrorMessage = "Request details must be 900 characters or fewer.")]
    public string ChangeDetails { get; set; } = string.Empty;
}
