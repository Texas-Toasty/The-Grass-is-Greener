using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents a published anonymous client review (Section 3.4.9, 3.8, BR-11).
/// Intentionally decoupled from CustomerAccount with no foreign key or personally identifiable fields
/// so neither public nor staff views can trace a review back to a specific customer.
/// </summary>
[Table("AnonymousReviews")]
[Index(nameof(SubmissionDate))]
public class AnonymousReview
{
    [Key]
    public int Id { get; set; }

    [Range(1, 5)]
    public int ServiceRating { get; set; }

    [Required]
    [MaxLength(2000)]
    public string FeedbackText { get; set; } = string.Empty;

    public ServiceCategory? ServiceCategory { get; set; }

    public DateTimeOffset SubmissionDate { get; set; } = DateTimeOffset.UtcNow;
}
