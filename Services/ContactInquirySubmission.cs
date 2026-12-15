using System.ComponentModel.DataAnnotations;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Form model for submitting a general Contact Us inquiry (FR-01.6, KAN-26).
/// Re-validated server-side in <see cref="ContactInquiryService"/> (DC-01).
/// </summary>
public class ContactInquirySubmission
{
    [Required(ErrorMessage = "Please enter your full name.")]
    [StringLength(150, ErrorMessage = "Full name must be 150 characters or fewer.")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please enter an email address.")]
    [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
    [StringLength(254, ErrorMessage = "Email address must be 254 characters or fewer.")]
    public string EmailAddress { get; set; } = string.Empty;

    [Phone(ErrorMessage = "Please enter a valid phone number.")]
    [StringLength(25, ErrorMessage = "Phone number must be 25 characters or fewer.")]
    public string? PhoneNumber { get; set; }

    [Required(ErrorMessage = "Please enter your message.")]
    [StringLength(2000, ErrorMessage = "Message must be 2000 characters or fewer.")]
    public string Message { get; set; } = string.Empty;
}
