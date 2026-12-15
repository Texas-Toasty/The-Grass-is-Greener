using System.ComponentModel.DataAnnotations;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Permitted contact and billing profile fields editable by the authenticated customer (FR-02.1, BR-01, SI-01).
/// </summary>
public class CustomerProfileUpdate
{
    [Required(ErrorMessage = "Please enter your full name.")]
    [StringLength(150, ErrorMessage = "Full name must be 150 characters or fewer.")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please enter a phone number.")]
    [Phone(ErrorMessage = "Please enter a valid phone number.")]
    [StringLength(25, ErrorMessage = "Phone number must be 25 characters or fewer.")]
    public string PhoneNumber { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please enter an email address.")]
    [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
    [StringLength(254, ErrorMessage = "Email address must be 254 characters or fewer.")]
    public string EmailAddress { get; set; } = string.Empty;

    /// <summary>
    /// Tokenized payment profile reference from the external payment gateway (SI-01).
    /// Raw card numbers or security codes are never stored.
    /// </summary>
    [Required(ErrorMessage = "Please enter a valid payment profile reference.")]
    [StringLength(200, ErrorMessage = "Billing profile reference must be 200 characters or fewer.")]
    public string BillingProfileReference { get; set; } = string.Empty;
}
