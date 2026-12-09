using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// General inquiry submitted via the public Contact Us form and routed to Office Administration (FR-01.6).
/// </summary>
[Table("ContactInquiries")]
[Index(nameof(ReferenceNumber), IsUnique = true)]
public class ContactInquiry
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(32)]
    public string ReferenceNumber { get; set; } = string.Empty;

    [Required]
    [MaxLength(150)]
    public string FullName { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    [MaxLength(254)]
    public string EmailAddress { get; set; } = string.Empty;

    [Phone]
    [MaxLength(25)]
    public string? PhoneNumber { get; set; }

    [Required]
    [MaxLength(2000)]
    public string Message { get; set; } = string.Empty;

    public DateTimeOffset SubmittedAt { get; set; } = DateTimeOffset.UtcNow;

    [Required]
    public ContactInquiryStatus Status { get; set; } = ContactInquiryStatus.New;

    public int? HandledByEmployeeId { get; set; }

    [ForeignKey(nameof(HandledByEmployeeId))]
    [InverseProperty(nameof(EmployeeAccount.HandledContactInquiries))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public EmployeeAccount? HandledByEmployee { get; set; }

    public DateTimeOffset? ResolvedAt { get; set; }
}
