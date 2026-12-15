using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Outcome of a customer portal operation, supporting field-level errors and authorization failure signaling.
/// </summary>
public class CustomerOperationResult
{
    public bool Success { get; init; }
    public bool IsForbidden { get; init; }
    public bool IsNotFound { get; init; }
    public string? Message { get; init; }
    public string? ReferenceNumber { get; init; }
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = new Dictionary<string, string>();

    public static CustomerOperationResult Ok(string? message = null, string? referenceNumber = null) =>
        new() { Success = true, Message = message, ReferenceNumber = referenceNumber };

    public static CustomerOperationResult ValidationFailure(Dictionary<string, string> fieldErrors, string? message = null) =>
        new() { Success = false, FieldErrors = fieldErrors, Message = message };

    public static CustomerOperationResult Forbidden(string message = "You do not have permission to access or modify that record.") =>
        new() { Success = false, IsForbidden = true, Message = message };

    public static CustomerOperationResult NotFound(string message = "The requested record could not be found.") =>
        new() { Success = false, IsNotFound = true, Message = message };
}

/// <summary>
/// Typed outcome wrapper when returning data (such as a customer dashboard or owned property).
/// </summary>
public class CustomerOperationResult<T> : CustomerOperationResult
{
    public T? Data { get; init; }

    public static CustomerOperationResult<T> OkData(T data) =>
        new() { Success = true, Data = data };

    public new static CustomerOperationResult<T> Forbidden(string message = "You do not have permission to access or modify that record.") =>
        new() { Success = false, IsForbidden = true, Message = message };

    public new static CustomerOperationResult<T> NotFound(string message = "The requested record could not be found.") =>
        new() { Success = false, IsNotFound = true, Message = message };
}

/// <summary>
/// Account-scoped dashboard view model for the authenticated customer.
/// </summary>
public sealed record CustomerDashboardData(
    CustomerAccount Account,
    IReadOnlyList<Property> Properties,
    IReadOnlyList<QuoteRequest> CommercialApprovalRequests);
