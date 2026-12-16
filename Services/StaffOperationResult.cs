namespace TheGrassIsGreener.Services;

/// <summary>
/// Outcome of a staff-side operation (scheduling, concerns, alerts). Same shape as the quote-review result:
/// field-level errors for form feedback plus explicit forbidden / not-found signals.
/// </summary>
public class StaffOperationResult
{
    public bool Success { get; init; }
    public bool IsForbidden { get; init; }
    public bool IsNotFound { get; init; }
    public string? Message { get; init; }
    public int? EntityId { get; init; }
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = new Dictionary<string, string>();

    public static StaffOperationResult Ok(string message, int? entityId = null) =>
        new() { Success = true, Message = message, EntityId = entityId };

    public static StaffOperationResult Invalid(Dictionary<string, string> errors, string? message = null) =>
        new() { Success = false, FieldErrors = errors, Message = message ?? "Please fix the highlighted fields." };

    /// <summary>A business rule blocked the action; the message explains which rule and why.</summary>
    public static StaffOperationResult RuleViolation(string message) =>
        new() { Success = false, Message = message };

    public static StaffOperationResult Forbidden(string? message = null) =>
        new() { Success = false, IsForbidden = true, Message = message ?? "You do not have permission to perform this action." };

    public static StaffOperationResult NotFound(string? message = null) =>
        new() { Success = false, IsNotFound = true, Message = message ?? "That record could not be found." };
}

public class StaffOperationResult<T> : StaffOperationResult
{
    public T? Data { get; init; }

    public static StaffOperationResult<T> WithData(T data) => new() { Success = true, Data = data };

    public static StaffOperationResult<T> FromFailure(StaffOperationResult failure) => new()
    {
        Success = false,
        IsForbidden = failure.IsForbidden,
        IsNotFound = failure.IsNotFound,
        Message = failure.Message
    };
}
