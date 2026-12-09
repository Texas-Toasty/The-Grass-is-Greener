using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Configurable approved Fargo-Moorhead service area zip codes (BR-02, NFR-06).
/// </summary>
[Table("ApprovedServiceZipCodes")]
[Index(nameof(ZipCode), IsUnique = true)]
public class ApprovedServiceZipCode
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(10)]
    public string ZipCode { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string City { get; set; } = string.Empty;

    [Required]
    [MaxLength(2)]
    public string State { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;
}
