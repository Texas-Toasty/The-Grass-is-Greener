using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents a prospective or commercial customer quote/estimate request (Section 3.4.3, 3.8).
/// </summary>
[Table("QuoteRequests")]
[Index(nameof(ReferenceNumber), IsUnique = true)]
[Index(nameof(ReviewStatus), nameof(BusinessDaySlaDeadline))]
public class QuoteRequest
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(32)]
    public string ReferenceNumber { get; set; } = string.Empty;

    [Required]
    [MaxLength(150)]
    public string RequesterName { get; set; } = string.Empty;

    [Required]
    [Phone]
    [MaxLength(25)]
    public string PhoneNumber { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    [MaxLength(254)]
    public string EmailAddress { get; set; } = string.Empty;

    [Required]
    [MaxLength(200)]
    public string PropertyStreetAddress { get; set; } = string.Empty;

    [Required]
    [MaxLength(10)]
    public string PropertyZipCode { get; set; } = string.Empty;

    [Required]
    public PropertyType PropertyType { get; set; }

    /// <summary>
    /// Indicates whether the target property passed Fargo-Moorhead service area validation (BR-02).
    /// </summary>
    public bool ServiceAreaValidated { get; set; }

    [MaxLength(1000)]
    public string? PropertyNotes { get; set; }

    [Required]
    public ServiceCategory RequestedServiceCategory { get; set; }

    /// <summary>
    /// Mowing and snow removal require <see cref="ContractTermType.SeasonalRecurring"/> (BR-03).
    /// </summary>
    [Required]
    public ContractTermType ContractType { get; set; }

    public DateTimeOffset SubmittedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Same-day response target when submitted during business hours (BR-06, FR-01.5).
    /// </summary>
    public DateTimeOffset? BusinessDaySlaDeadline { get; set; }

    [Required]
    public QuoteSlaStatus SlaStatus { get; set; } = QuoteSlaStatus.NotApplicable;

    [Required]
    public QuoteReviewStatus ReviewStatus { get; set; } = QuoteReviewStatus.Submitted;

    /// <summary>
    /// Flagged true for commercial properties requiring Office Administrator pricing/schedule approval (FR-02.2, UC-01 4a).
    /// </summary>
    public bool RequiresCommercialApproval { get; set; }

    public int? ReviewedByEmployeeId { get; set; }

    [ForeignKey(nameof(ReviewedByEmployeeId))]
    [InverseProperty(nameof(EmployeeAccount.ReviewedQuoteRequests))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public EmployeeAccount? ReviewedByEmployee { get; set; }

    public DateTimeOffset? ReviewedAt { get; set; }

    /// <summary>
    /// Price quoted to the customer when the Office Administrator approves the request (FR-03.4, UC-03).
    /// Becomes the contract's approved pricing on activation.
    /// </summary>
    [Precision(18, 2)]
    public decimal? QuotedPrice { get; set; }

    /// <summary>
    /// Internal Office Administrator notes: approval remarks or the reason a request was declined.
    /// </summary>
    [MaxLength(2000)]
    public string? ReviewNotes { get; set; }

    /// <summary>
    /// When an Office Administrator approved commercial pricing and scheduling (FR-02.2, UC-01 4a).
    /// </summary>
    public DateTimeOffset? CommercialApprovedAt { get; set; }

    /// <summary>
    /// When the customer accepted the approved quote, triggering service contract activation (UC-03).
    /// </summary>
    public DateTimeOffset? CustomerAcceptedAt { get; set; }

    /// <summary>
    /// Record of each customer follow-up made by office staff (BR-06).
    /// </summary>
    [InverseProperty(nameof(QuoteContactLog.QuoteRequest))]
    public ICollection<QuoteContactLog> ContactLogs { get; set; } = new List<QuoteContactLog>();

    /// <summary>
    /// Optional 1-to-1 link to the ServiceContract created if this quote is approved and converted (Section 3.8).
    /// </summary>
    [InverseProperty(nameof(ServiceContract.OriginatingQuoteRequest))]
    public ServiceContract? ConvertedServiceContract { get; set; }
}
