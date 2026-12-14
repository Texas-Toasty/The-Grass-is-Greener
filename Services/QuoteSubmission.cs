using System.ComponentModel.DataAnnotations;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Form model for the public quote request (FR-01.2, UC-01). Annotations give instant field-level
/// feedback in the browser; <see cref="QuoteRequestService"/> re-validates everything server-side (DC-01).
/// </summary>
public class QuoteSubmission
{
    [Required(ErrorMessage = "Please enter your full name.")]
    [StringLength(150)]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please enter a phone number.")]
    [Phone(ErrorMessage = "Please enter a valid phone number.")]
    [StringLength(25)]
    public string PhoneNumber { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please enter an email address.")]
    [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
    [StringLength(254)]
    public string EmailAddress { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please enter the property street address.")]
    [StringLength(200)]
    public string StreetAddress { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please enter the property ZIP code.")]
    [RegularExpression(@"^\d{5}(-\d{4})?$", ErrorMessage = "Please enter a 5-digit ZIP code.")]
    public string ZipCode { get; set; } = string.Empty;

    public PropertyType PropertyType { get; set; } = PropertyType.Residential;

    public ServiceCategory ServiceCategory { get; set; } = ServiceCategory.Mowing;

    /// <summary>
    /// Customer agreement to a recurring seasonal contract. Required for mowing and snow removal (BR-03).
    /// </summary>
    public bool AcceptsSeasonalContract { get; set; }

    [StringLength(1000)]
    public string? PropertyNotes { get; set; }
}
