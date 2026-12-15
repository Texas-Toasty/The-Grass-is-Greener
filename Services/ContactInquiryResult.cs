namespace TheGrassIsGreener.Services;

/// <summary>
/// Outcome of submitting a general Contact Us inquiry (FR-01.6).
/// </summary>
public class ContactInquiryResult
{
    public bool Success { get; init; }
    public string? ReferenceNumber { get; init; }
    public string? ConfirmationMessage { get; init; }
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = new Dictionary<string, string>();

    public static ContactInquiryResult Failure(Dictionary<string, string> fieldErrors) =>
        new() { Success = false, FieldErrors = fieldErrors };
}
