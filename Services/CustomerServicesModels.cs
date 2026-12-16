using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Account-scoped overview of contracts, upcoming/past appointments, service offerings, and pending enrollment requests (KAN-29).
/// </summary>
public sealed record CustomerServicesOverview(
    CustomerAccount Account,
    IReadOnlyList<Property> Properties,
    IReadOnlyList<ServiceContract> Contracts,
    IReadOnlyList<ServiceAppointment> UpcomingAppointments,
    IReadOnlyList<ServiceAppointment> PastAppointments,
    IReadOnlyList<QuoteRequest> PendingEnrollmentRequests,
    IReadOnlyList<ServiceOffering> AvailableOfferings);

/// <summary>
/// Pre-confirmation summary indicating whether cancelling an appointment or contract incurs a fee (BR-05, UC-02, KAN-30).
/// </summary>
public sealed record CancellationPreview(
    bool IsContract,
    int TargetId,
    string Summary,
    bool RequiresCancellationFee,
    decimal CancellationFeeAmount,
    int CutoffHours,
    string FeeExplanation);
