using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Verifies client review eligibility and publishes anonymous reviews decoupled from customer identity
/// (FR-07.1, FR-07.2, BR-11, UC-06, KAN-9).
/// </summary>
public class AnonymousReviewService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider)
{
    public async Task<IReadOnlyList<PublishedReviewDto>> GetPublishedReviewsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        return await db.AnonymousReviews
            .AsNoTracking()
            .OrderByDescending(r => r.SubmissionDate)
            .Select(r => new PublishedReviewDto(
                r.Id,
                r.ServiceRating,
                r.FeedbackText,
                r.ServiceCategory,
                r.SubmissionDate))
            .ToListAsync(ct);
    }

    public async Task<ReviewEligibilityResult> CheckEligibilityAsync(
        int? authenticatedCustomerId,
        CancellationToken ct = default)
    {
        if (authenticatedCustomerId is not > 0)
        {
            return new ReviewEligibilityResult(
                false,
                "Only verified current or prior customers with at least one completed service or contract can submit a review.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var account = await db.CustomerAccounts
            .AsNoTracking()
            .Include(c => c.ServiceContracts)
                .ThenInclude(sc => sc.Appointments)
            .FirstOrDefaultAsync(c => c.Id == authenticatedCustomerId.Value, ct);

        if (account is null || !account.IsEligibleForReview)
        {
            return new ReviewEligibilityResult(
                false,
                "You need an active or prior client account with at least one completed service or contract before leaving a review.");
        }

        return new ReviewEligibilityResult(true, null);
    }

    public async Task<ReviewSubmissionResult> SubmitReviewAsync(
        int? authenticatedCustomerId,
        ReviewSubmission input,
        CancellationToken ct = default)
    {
        var eligibility = await CheckEligibilityAsync(authenticatedCustomerId, ct);
        if (!eligibility.IsEligible)
            return ReviewSubmissionResult.Ineligible(eligibility.Reason!);

        var errors = Validate(input);
        if (errors.Count > 0)
            return ReviewSubmissionResult.ValidationFailure(errors);

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // Store only non-identifying review fields so customer identity cannot be traced (BR-11, Section 3.8).
        var review = new AnonymousReview
        {
            ServiceRating = input.ServiceRating,
            ServiceCategory = input.ServiceCategory,
            FeedbackText = input.FeedbackText.Trim(),
            SubmissionDate = timeProvider.GetUtcNow()
        };

        db.AnonymousReviews.Add(review);
        await db.SaveChangesAsync(ct);

        return ReviewSubmissionResult.Ok(
            "Thank you! Your anonymous review has been published without any personally identifiable information.");
    }

    private static Dictionary<string, string> Validate(ReviewSubmission input)
    {
        var errors = new Dictionary<string, string>();

        if (input.ServiceRating is < 1 or > 5)
            errors[nameof(ReviewSubmission.ServiceRating)] = "Please select a rating between 1 and 5.";

        if (input.ServiceCategory is { } category && !Enum.IsDefined(category))
            errors[nameof(ReviewSubmission.ServiceCategory)] = "Please select a valid service category.";

        if (string.IsNullOrWhiteSpace(input.FeedbackText))
            errors[nameof(ReviewSubmission.FeedbackText)] = "Please enter your review comments.";
        else if (input.FeedbackText.Trim().Length > 2000)
            errors[nameof(ReviewSubmission.FeedbackText)] = "Review comments must be 2000 characters or fewer.";

        return errors;
    }
}
