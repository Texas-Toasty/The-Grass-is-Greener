using System.ComponentModel.DataAnnotations;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Input model for an existing customer requesting enrollment in an additional service (FR-02.3, BR-03, KAN-29).
/// </summary>
public class ServiceEnrollmentInput
{
    [Range(1, int.MaxValue, ErrorMessage = "Please select one of your properties.")]
    public int PropertyId { get; set; }

    public ServiceCategory ServiceCategory { get; set; } = ServiceCategory.Mowing;

    /// <summary>
    /// Required for mowing and snow removal per BR-03 (recurring seasonal contract only).
    /// </summary>
    public bool AcceptsSeasonalContract { get; set; }

    [StringLength(1000, ErrorMessage = "Notes must be 1000 characters or fewer.")]
    public string? Notes { get; set; }
}
