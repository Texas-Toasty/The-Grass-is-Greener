using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Manages authenticated customer service contracts, additional service enrollment, and appointment history
/// while enforcing strict account-scoped access control (FR-02.1, FR-02.3, BR-03, BR-09, BR-10, KAN-29).
/// </summary>
public class CustomerServicesManager(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider)
{
    public async Task<CustomerOperationResult<CustomerServicesOverview>> GetOverviewAsync(
        int authenticatedCustomerId,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var account = await db.CustomerAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == authenticatedCustomerId, ct);

        if (account is null)
            return CustomerOperationResult<CustomerServicesOverview>.NotFound("Customer account could not be found.");

        var properties = await db.Properties
            .AsNoTracking()
            .Where(p => p.CustomerAccountId == authenticatedCustomerId)
            .OrderBy(p => p.Id)
            .ToListAsync(ct);

        var contracts = await db.ServiceContracts
            .AsNoTracking()
            .Include(c => c.Property)
            .Include(c => c.OriginatingQuoteRequest)
            .Where(c => c.CustomerAccountId == authenticatedCustomerId)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync(ct);

        var allAppointments = await db.ServiceAppointments
            .AsNoTracking()
            .Include(a => a.ServiceContract)
            .Include(a => a.Property)
            .Where(a => a.ServiceContract.CustomerAccountId == authenticatedCustomerId)
            .ToListAsync(ct);

        var todayCentral = DateOnly.FromDateTime(BusinessTime.ToCentral(timeProvider.GetUtcNow()).DateTime);

        var upcoming = allAppointments
            .Where(a => a.Status != AppointmentStatus.Completed
                        && a.Status != AppointmentStatus.Cancelled
                        && a.ScheduledDate >= todayCentral)
            .OrderBy(a => a.ScheduledDate)
            .ThenBy(a => a.WindowStart)
            .ToList();

        var past = allAppointments
            .Where(a => a.Status is AppointmentStatus.Completed or AppointmentStatus.Cancelled
                        || a.ScheduledDate < todayCentral)
            .OrderByDescending(a => a.ScheduledDate)
            .ThenByDescending(a => a.WindowStart)
            .ToList();

        var propertyAddresses = properties
            .Select(p => p.StreetAddress)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var pendingEnrollments = await db.QuoteRequests
            .AsNoTracking()
            .Where(q => q.ConvertedServiceContract == null
                        && q.ReviewStatus != QuoteReviewStatus.Declined
                        && (q.EmailAddress == account.EmailAddress
                            || propertyAddresses.Contains(q.PropertyStreetAddress)))
            .OrderByDescending(q => q.SubmittedAt)
            .ToListAsync(ct);

        var offerings = await db.ServiceOfferings
            .AsNoTracking()
            .Where(o => o.IsActive)
            .OrderBy(o => o.ServiceCategory)
            .ToListAsync(ct);

        return CustomerOperationResult<CustomerServicesOverview>.OkData(
            new CustomerServicesOverview(
                account,
                properties,
                contracts,
                upcoming,
                past,
                pendingEnrollments,
                offerings));
    }

    public async Task<CustomerOperationResult<ServiceContract>> GetOwnedContractAsync(
        int authenticatedCustomerId,
        int contractId,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var contract = await db.ServiceContracts
            .AsNoTracking()
            .Include(c => c.Property)
            .Include(c => c.Appointments)
            .FirstOrDefaultAsync(c => c.Id == contractId, ct);

        if (contract is null)
            return CustomerOperationResult<ServiceContract>.NotFound("Service contract could not be found.");

        if (contract.CustomerAccountId != authenticatedCustomerId)
        {
            await LogDeniedAccessAsync(
                db,
                authenticatedCustomerId,
                "UnauthorizedContractReadAttempt",
                nameof(ServiceContract),
                contractId,
                ct);
            return CustomerOperationResult<ServiceContract>.Forbidden();
        }

        return CustomerOperationResult<ServiceContract>.OkData(contract);
    }

    /// <summary>
    /// Enforces BR-02 and BR-03, then routes an existing customer's additional service enrollment request
    /// to Office Administration for pricing/contract activation and Master Schedule placement (FR-02.3, BR-15).
    /// </summary>
    public async Task<CustomerOperationResult> RequestAdditionalServiceAsync(
        int authenticatedCustomerId,
        ServiceEnrollmentInput input,
        CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string>();

        if (!Enum.IsDefined(input.ServiceCategory))
            errors[nameof(ServiceEnrollmentInput.ServiceCategory)] = "Please choose a valid service category.";

        var seasonalRequired = QuoteRequestService.RequiresSeasonalContract(input.ServiceCategory);
        if (seasonalRequired && !input.AcceptsSeasonalContract)
        {
            errors[nameof(ServiceEnrollmentInput.AcceptsSeasonalContract)] =
                "Mowing and snow removal require a recurring seasonal contract; one-time bookings are not allowed.";
        }

        if (!string.IsNullOrWhiteSpace(input.Notes) && input.Notes.Trim().Length > 1000)
            errors[nameof(ServiceEnrollmentInput.Notes)] = "Notes must be 1000 characters or fewer.";

        if (errors.Count > 0)
            return CustomerOperationResult.ValidationFailure(errors);

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var account = await db.CustomerAccounts
            .FirstOrDefaultAsync(c => c.Id == authenticatedCustomerId, ct);

        if (account is null)
            return CustomerOperationResult.NotFound("Customer account could not be found.");

        var property = await db.Properties
            .FirstOrDefaultAsync(p => p.Id == input.PropertyId, ct);

        if (property is null)
        {
            errors[nameof(ServiceEnrollmentInput.PropertyId)] = "Please select one of your properties.";
            return CustomerOperationResult.ValidationFailure(errors);
        }

        if (property.CustomerAccountId != authenticatedCustomerId)
        {
            await LogDeniedAccessAsync(
                db,
                authenticatedCustomerId,
                "UnauthorizedServiceEnrollmentAttempt",
                nameof(Property),
                input.PropertyId,
                ct);
            return CustomerOperationResult.Forbidden();
        }

        var zip5 = property.ZipCode.Trim().Length >= 5 ? property.ZipCode.Trim()[..5] : string.Empty;
        var inArea = property.ServiceAreaValidated
                     || await db.ApprovedServiceZipCodes.AnyAsync(z => z.IsActive && z.ZipCode == zip5, ct);

        if (!inArea)
        {
            errors[nameof(ServiceEnrollmentInput.PropertyId)] =
                "Selected property is outside the approved Fargo-Moorhead service area.";
            return CustomerOperationResult.ValidationFailure(errors);
        }

        var config = await db.SystemConfigurations.OrderBy(c => c.Id).FirstOrDefaultAsync(ct)
                     ?? new SystemConfiguration();

        var now = timeProvider.GetUtcNow();
        var (inBusinessHours, deadline) = QuoteRequestService.GetBusinessHourSla(now, config);
        var reference = await GenerateUniqueReferenceAsync(db, now, ct);

        var notesText = string.IsNullOrWhiteSpace(input.Notes)
            ? "[Additional Service Enrollment Request]"
            : $"[Additional Service Enrollment Request] {input.Notes.Trim()}";

        var enrollmentRequest = new QuoteRequest
        {
            ReferenceNumber = reference,
            RequesterName = account.FullName,
            PhoneNumber = account.PhoneNumber,
            EmailAddress = account.EmailAddress,
            PropertyStreetAddress = property.StreetAddress,
            PropertyZipCode = property.ZipCode,
            PropertyType = property.PropertyType,
            ServiceAreaValidated = true,
            PropertyNotes = notesText,
            RequestedServiceCategory = input.ServiceCategory,
            ContractType = seasonalRequired
                ? ContractTermType.SeasonalRecurring
                : ContractTermType.LandscapingProjectScope,
            SubmittedAt = now,
            BusinessDaySlaDeadline = deadline,
            SlaStatus = inBusinessHours ? QuoteSlaStatus.PendingSameDay : QuoteSlaStatus.NotApplicable,
            ReviewStatus = QuoteReviewStatus.PendingOfficeReview,
            RequiresCommercialApproval = account.CustomerType == CustomerType.Commercial
                                         || property.PropertyType == PropertyType.Commercial
        };

        db.QuoteRequests.Add(enrollmentRequest);
        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = now,
            ActorRole = "Customer",
            ActorIdentifier = account.EmailAddress,
            ActionPerformed = "AdditionalServiceEnrollmentRequested",
            TargetEntity = nameof(QuoteRequest),
            TargetEntityId = reference,
            AuthorizationOutcome = AuditAuthorizationOutcome.Succeeded,
            Details = $"Requested {input.ServiceCategory} ({enrollmentRequest.ContractType}) for property #{property.Id}."
        });

        await db.SaveChangesAsync(ct);

        return CustomerOperationResult.Ok(
            $"Additional service request submitted (Reference: {reference}). Office Administration will finalize pricing and schedule your service.",
            reference);
    }

    private async Task LogDeniedAccessAsync(
        GrassIsGreenerDbContext db,
        int authenticatedCustomerId,
        string actionPerformed,
        string targetEntity,
        int targetId,
        CancellationToken ct)
    {
        var actorEmail = await db.CustomerAccounts
            .AsNoTracking()
            .Where(c => c.Id == authenticatedCustomerId)
            .Select(c => c.EmailAddress)
            .FirstOrDefaultAsync(ct);

        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = timeProvider.GetUtcNow(),
            ActorRole = "Customer",
            ActorIdentifier = actorEmail ?? $"CustomerId:{authenticatedCustomerId}",
            ActionPerformed = actionPerformed,
            TargetEntity = targetEntity,
            TargetEntityId = targetId.ToString(),
            AuthorizationOutcome = AuditAuthorizationOutcome.Denied,
            Details = $"Blocked cross-account access attempt by customer #{authenticatedCustomerId} on {targetEntity} #{targetId}."
        });

        await db.SaveChangesAsync(ct);
    }

    private static async Task<string> GenerateUniqueReferenceAsync(
        GrassIsGreenerDbContext db,
        DateTimeOffset now,
        CancellationToken ct)
    {
        const string alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var reference = $"SV-{now:yyyyMMdd}-{RandomNumberGenerator.GetString(alphabet, 6)}";
            if (!await db.QuoteRequests.AnyAsync(q => q.ReferenceNumber == reference, ct))
                return reference;
        }

        throw new InvalidOperationException("Could not generate a unique service enrollment reference number.");
    }
}
