using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

public sealed record ReviewEligibilityResult(bool IsEligible, string? Reason);

public sealed record PublishedReviewDto(
    int Id,
    int ServiceRating,
    string FeedbackText,
    ServiceCategory? ServiceCategory,
    DateTimeOffset SubmissionDate);

public class ReviewSubmissionResult
{
    public bool Success { get; init; }
    public bool IsIneligible { get; init; }
    public string? ConfirmationMessage { get; init; }
    public string? ErrorMessage { get; init; }
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = new Dictionary<string, string>();

    public static ReviewSubmissionResult Ok(string message) =>
        new() { Success = true, ConfirmationMessage = message };

    public static ReviewSubmissionResult Ineligible(string message) =>
        new() { Success = false, IsIneligible = true, ErrorMessage = message };

    public static ReviewSubmissionResult ValidationFailure(Dictionary<string, string> errors) =>
        new() { Success = false, FieldErrors = errors };
}
