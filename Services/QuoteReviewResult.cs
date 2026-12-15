using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Outcome of an Office Administrator quote-review operation. Mirrors the customer-portal result pattern:
/// field-level errors for form feedback plus explicit forbidden / not-found signals.
/// </summary>
public class QuoteReviewResult
{
    public bool Success { get; init; }
    public bool IsForbidden { get; init; }
    public bool IsNotFound { get; init; }
    public string? Message { get; init; }
    public int? ContractId { get; init; }
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = new Dictionary<string, string>();

    public static QuoteReviewResult Ok(string message, int? contractId = null) =>
        new() { Success = true, Message = message, ContractId = contractId };

    public static QuoteReviewResult Invalid(Dictionary<string, string> errors) =>
        new() { Success = false, FieldErrors = errors, Message = "Please fix the highlighted fields." };

    /// <summary>A business rule blocked the action (e.g. wrong status).</summary>
    public static QuoteReviewResult RuleViolation(string message) =>
        new() { Success = false, Message = message };

    public static QuoteReviewResult Forbidden() =>
        new() { Success = false, IsForbidden = true, Message = "Only active Office Administrators can perform this action." };

    public static QuoteReviewResult NotFound() =>
        new() { Success = false, IsNotFound = true, Message = "That quote request could not be found." };
}

/// <summary>Result carrying data for read operations.</summary>
public class QuoteReviewResult<T> : QuoteReviewResult
{
    public T? Data { get; init; }

    public static QuoteReviewResult<T> WithData(T data) => new() { Success = true, Data = data };

    public static QuoteReviewResult<T> FromFailure(QuoteReviewResult failure) => new()
    {
        Success = false,
        IsForbidden = failure.IsForbidden,
        IsNotFound = failure.IsNotFound,
        Message = failure.Message
    };
}

/// <summary>Which slice of the quote queue to show.</summary>
public enum QuoteQueueFilter
{
    /// <summary>Pending office review or contacted and awaiting a decision (the working queue).</summary>
    Open = 0,
    /// <summary>Approved; waiting for the customer to accept.</summary>
    AwaitingCustomer = 1,
    /// <summary>Customer accepted and a service contract was created.</summary>
    Converted = 2,
    Declined = 3
}

public sealed record QuoteQueueItem(
    int Id,
    string ReferenceNumber,
    string RequesterName,
    ServiceCategory ServiceCategory,
    PropertyType PropertyType,
    string ZipCode,
    DateTimeOffset SubmittedAt,
    DateTimeOffset? SlaDeadline,
    QuoteSlaStatus SlaStatus,
    QuoteReviewStatus ReviewStatus,
    bool RequiresCommercialApproval,
    bool HasContract)
{
    /// <summary>True while a same-business-day response is still owed (BR-06).</summary>
    public bool IsSameDayPending => SlaStatus == QuoteSlaStatus.PendingSameDay && SlaDeadline is not null;
}

public sealed record QuoteQueueCounts(int Open, int OpenOverdue, int AwaitingCustomer, int Converted, int Declined);

public sealed record QuoteQueueView(IReadOnlyList<QuoteQueueItem> Items, QuoteQueueCounts Counts);

/// <summary>Everything the review page needs about one quote request.</summary>
public sealed record QuoteReviewDetail(
    QuoteRequest Request,
    ServiceOffering? StandardOffering,
    CustomerAccount? ExistingCustomer);
