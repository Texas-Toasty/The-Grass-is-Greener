using System.ComponentModel.DataAnnotations;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Form model for creating or updating a customer property and its crew instructions (FR-02.2, BR-02).
/// </summary>
public class PropertyFormModel
{
    public int? Id { get; set; }

    [Required(ErrorMessage = "Please enter the property street address.")]
    [StringLength(200, ErrorMessage = "Street address must be 200 characters or fewer.")]
    public string StreetAddress { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please enter the property ZIP code.")]
    [RegularExpression(@"^\d{5}(-\d{4})?$", ErrorMessage = "Please enter a 5-digit ZIP code (e.g., 58102).")]
    public string ZipCode { get; set; } = string.Empty;

    public PropertyType PropertyType { get; set; } = PropertyType.Residential;

    [StringLength(1000, ErrorMessage = "Crew instructions must be 1000 characters or fewer.")]
    public string? SpecialInstructions { get; set; }
}
