using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Publicly visible service catalog entry and standard pricing (FR-01.1, BR-12).
/// </summary>
[Table("ServiceOfferings")]
public class ServiceOffering
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(150)]
    public string Name { get; set; } = string.Empty;

    [Required]
    public ServiceCategory ServiceCategory { get; set; }

    [Required]
    [MaxLength(1500)]
    public string Description { get; set; } = string.Empty;

    [Precision(18, 2)]
    public decimal StandardBasePrice { get; set; }

    [Required]
    [MaxLength(50)]
    public string PricingUnit { get; set; } = string.Empty;

    /// <summary>
    /// True for mowing and snow removal per BR-03 (recurring seasonal contract required).
    /// </summary>
    public bool RequiresSeasonalContract { get; set; }

    public bool IsActive { get; set; } = true;
}
