using System.ComponentModel.DataAnnotations;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Form model for submitting an anonymous service review (FR-07, UC-06, KAN-9).
/// Re-validated server-side in <see cref="AnonymousReviewService"/> (DC-01).
/// </summary>
public class ReviewSubmission
{
    [Range(1, 5, ErrorMessage = "Please select a rating between 1 and 5.")]
    public int ServiceRating { get; set; } = 5;

    public ServiceCategory? ServiceCategory { get; set; }

    [Required(ErrorMessage = "Please enter your review comments.")]
    [StringLength(2000, ErrorMessage = "Review comments must be 2000 characters or fewer.")]
    public string FeedbackText { get; set; } = string.Empty;
}
