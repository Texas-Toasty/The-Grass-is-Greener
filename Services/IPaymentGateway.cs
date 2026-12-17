using System.Collections.Concurrent;

namespace TheGrassIsGreener.Services;

/// <summary>What the payment gateway needs to authorize one payment (SI-01).</summary>
public sealed record PaymentGatewayRequest(
    decimal Amount,
    string PaymentMethodToken,
    string IdempotencyKey,
    string Description);

/// <summary>The gateway's answer. Card security codes are never part of this exchange (SI-01).</summary>
public sealed record PaymentGatewayResult(
    bool Approved,
    string? TransactionId,
    bool InvalidBillingInformation,
    string? FailureMessage);

/// <summary>
/// Payment gateway interface (SI-01). Swap the DI registration to connect a real processor; the rest of the
/// system only ever sees a tokenized payment method and an approve/decline answer.
/// </summary>
public interface IPaymentGateway
{
    Task<PaymentGatewayResult> AuthorizeAsync(PaymentGatewayRequest request, CancellationToken ct = default);
}

/// <summary>
/// Development stand-in for the payment processor. Approves any non-empty token except the test tokens
/// <c>pm_declined</c> (declined) and <c>pm_invalid</c> (invalid billing information). Like real gateways it is
/// idempotent per key: the same key always returns the same answer.
/// </summary>
public sealed class MockPaymentGateway : IPaymentGateway
{
    private readonly ConcurrentDictionary<string, PaymentGatewayResult> answers = new();

    public Task<PaymentGatewayResult> AuthorizeAsync(PaymentGatewayRequest request, CancellationToken ct = default)
    {
        var result = answers.GetOrAdd(request.IdempotencyKey, _ => Decide(request));
        return Task.FromResult(result);
    }

    private static PaymentGatewayResult Decide(PaymentGatewayRequest request)
    {
        var token = request.PaymentMethodToken.Trim();
        if (token.Length == 0 || token == "pm_invalid")
            return new PaymentGatewayResult(false, null, true, "The billing information could not be validated.");
        if (token == "pm_declined")
            return new PaymentGatewayResult(false, null, false, "The card was declined.");
        return new PaymentGatewayResult(true, "txn_" + Guid.NewGuid().ToString("N")[..16], false, null);
    }
}
