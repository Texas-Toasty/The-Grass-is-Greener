namespace TheGrassIsGreener.Services;

/// <summary>
/// Outcome of a quote submission. <see cref="FieldErrors"/> is keyed by <see cref="QuoteSubmission"/>
/// property name so the UI can show field-specific messages (Section 3.2.1.5).
/// </summary>
public class QuoteSubmissionResult
{
    public bool Success { get; init; }
    public string? ReferenceNumber { get; init; }
    public string? FollowUpMessage { get; init; }
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = new Dictionary<string, string>();

    public static QuoteSubmissionResult Failure(Dictionary<string, string> errors) =>
        new() { Success = false, FieldErrors = errors };
}
