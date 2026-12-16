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
    TimeProvider timeProvider,
    INotificationService notifications)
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

    public async Task<CustomerOperationResult<CancellationPreview>> PreviewAppointmentCancellationAsync(
        int authenticatedCustomerId,
        int appointmentId,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var appointment = await db.ServiceAppointments
            .AsNoTracking()
            .Include(a => a.ServiceContract)
            .Include(a => a.Property)
            .FirstOrDefaultAsync(a => a.Id == appointmentId, ct);

        if (appointment is null)
            return CustomerOperationResult<CancellationPreview>.NotFound("Service appointment could not be found.");

        if (appointment.ServiceContract.CustomerAccountId != authenticatedCustomerId)
        {
            await LogDeniedAccessAsync(
                db,
                authenticatedCustomerId,
                "UnauthorizedAppointmentCancellationPreviewAttempt",
                nameof(ServiceAppointment),
                appointmentId,
                ct);
            return CustomerOperationResult<CancellationPreview>.Forbidden();
        }

        if (!IsCancellableAppointment(appointment.Status))
        {
            return new CustomerOperationResult<CancellationPreview>
            {
                Success = false,
                Message = $"Appointments with status '{appointment.Status}' cannot be cancelled."
            };
        }

        var config = await db.SystemConfigurations.AsNoTracking().OrderBy(c => c.Id).FirstOrDefaultAsync(ct)
                     ?? new SystemConfiguration();

        var now = timeProvider.GetUtcNow();
        var isLastMinute = IsAppointmentLastMinute(appointment, now, config);
        var summary = $"{appointment.ServiceContract.ServiceCategory} at {appointment.Property.StreetAddress} on {appointment.ScheduledDate:ddd, MMM d, yyyy} ({appointment.WindowStart:h:mm tt} - {appointment.WindowEnd:h:mm tt})";
        var explanation = isLastMinute
            ? $"This appointment is today or within the {config.LastMinuteCancellationCutoffHours}-hour last-minute cancellation window. Confirming will flag your account for a {config.CancellationFeeAmount:C} cancellation fee on your next invoice."
            : $"This appointment is outside the {config.LastMinuteCancellationCutoffHours}-hour last-minute window. No cancellation fee applies.";

        return CustomerOperationResult<CancellationPreview>.OkData(
            new CancellationPreview(
                IsContract: false,
                TargetId: appointment.Id,
                Summary: summary,
                RequiresCancellationFee: isLastMinute,
                CancellationFeeAmount: isLastMinute ? config.CancellationFeeAmount : 0m,
                CutoffHours: config.LastMinuteCancellationCutoffHours,
                FeeExplanation: explanation));
    }

    public async Task<CustomerOperationResult> ConfirmCancelAppointmentAsync(
        int authenticatedCustomerId,
        int appointmentId,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var appointment = await db.ServiceAppointments
            .Include(a => a.ServiceContract)
                .ThenInclude(c => c.CustomerAccount)
            .Include(a => a.Property)
            .FirstOrDefaultAsync(a => a.Id == appointmentId, ct);

        if (appointment is null)
            return CustomerOperationResult.NotFound("Service appointment could not be found.");

        if (appointment.ServiceContract.CustomerAccountId != authenticatedCustomerId)
        {
            await LogDeniedAccessAsync(
                db,
                authenticatedCustomerId,
                "UnauthorizedAppointmentCancellationAttempt",
                nameof(ServiceAppointment),
                appointmentId,
                ct);
            return CustomerOperationResult.Forbidden();
        }

        if (!IsCancellableAppointment(appointment.Status))
        {
            return CustomerOperationResult.ValidationFailure(
                new Dictionary<string, string>(),
                $"Appointments with status '{appointment.Status}' cannot be cancelled.");
        }

        var config = await db.SystemConfigurations.AsNoTracking().OrderBy(c => c.Id).FirstOrDefaultAsync(ct)
                     ?? new SystemConfiguration();

        var now = timeProvider.GetUtcNow();
        var isLastMinute = IsAppointmentLastMinute(appointment, now, config);
        var account = appointment.ServiceContract.CustomerAccount;

        appointment.Status = AppointmentStatus.Cancelled;
        appointment.CancelledAt = now;
        appointment.TriggeredCancellationFee = isLastMinute;

        if (isLastMinute)
        {
            account.CancellationFeeFlag = true;
            account.UpdatedAt = now;
        }

        RecordCancellationAuditAndOfficeNotice(
            db,
            now,
            account.EmailAddress,
            "AppointmentCancelledByCustomer",
            nameof(ServiceAppointment),
            appointment.Id.ToString(),
            $"Cancelled {appointment.ServiceContract.ServiceCategory} appointment on {appointment.ScheduledDate:yyyy-MM-dd} at {appointment.Property.StreetAddress}. Last-minute fee flagged: {isLastMinute}.");

        await db.SaveChangesAsync(ct);

        await NotifyOfficeAdminsOfCancellationAsync(
            db,
            $"Customer cancelled {appointment.ServiceContract.ServiceCategory} appointment",
            $"{account.FullName} ({account.EmailAddress}) cancelled their {appointment.ServiceContract.ServiceCategory} appointment on " +
            $"{appointment.ScheduledDate:yyyy-MM-dd} at {appointment.Property.StreetAddress}. Last-minute fee flagged: {isLastMinute}.",
            ct);

        var msg = isLastMinute
            ? $"Appointment cancelled and Office Administration notified. Because this was a same-day or within-{config.LastMinuteCancellationCutoffHours}-hour cancellation, your account has been flagged for a {config.CancellationFeeAmount:C} cancellation fee on your next invoice."
            : "Appointment cancelled with no cancellation fee. Office Administration has been notified.";

        return CustomerOperationResult.Ok(msg);
    }

    public async Task<CustomerOperationResult<CancellationPreview>> PreviewContractCancellationAsync(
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
            return CustomerOperationResult<CancellationPreview>.NotFound("Service contract could not be found.");

        if (contract.CustomerAccountId != authenticatedCustomerId)
        {
            await LogDeniedAccessAsync(
                db,
                authenticatedCustomerId,
                "UnauthorizedContractCancellationPreviewAttempt",
                nameof(ServiceContract),
                contractId,
                ct);
            return CustomerOperationResult<CancellationPreview>.Forbidden();
        }

        if (!IsCancellableContract(contract.ContractStatus))
        {
            return new CustomerOperationResult<CancellationPreview>
            {
                Success = false,
                Message = $"Service contracts with status '{contract.ContractStatus}' cannot be cancelled."
            };
        }

        var config = await db.SystemConfigurations.AsNoTracking().OrderBy(c => c.Id).FirstOrDefaultAsync(ct)
                     ?? new SystemConfiguration();

        var now = timeProvider.GetUtcNow();
        var todayCentral = DateOnly.FromDateTime(BusinessTime.ToCentral(now).DateTime);
        var openAppointments = contract.Appointments
            .Where(a => IsCancellableAppointment(a.Status) && a.ScheduledDate >= todayCentral)
            .ToList();

        var triggersFee = openAppointments.Any(a => IsAppointmentLastMinute(a, now, config));
        var summary = $"{contract.ServiceCategory} service at {contract.Property.StreetAddress} ({openAppointments.Count} upcoming appointment(s) will also be cancelled)";
        var explanation = triggersFee
            ? $"This service has an upcoming appointment today or within the {config.LastMinuteCancellationCutoffHours}-hour cancellation window. Cancelling now will flag your account for a {config.CancellationFeeAmount:C} cancellation fee on your next invoice."
            : $"No upcoming appointments fall within the {config.LastMinuteCancellationCutoffHours}-hour cancellation window. No cancellation fee applies.";

        return CustomerOperationResult<CancellationPreview>.OkData(
            new CancellationPreview(
                IsContract: true,
                TargetId: contract.Id,
                Summary: summary,
                RequiresCancellationFee: triggersFee,
                CancellationFeeAmount: triggersFee ? config.CancellationFeeAmount : 0m,
                CutoffHours: config.LastMinuteCancellationCutoffHours,
                FeeExplanation: explanation));
    }

    public async Task<CustomerOperationResult> ConfirmCancelContractAsync(
        int authenticatedCustomerId,
        int contractId,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var contract = await db.ServiceContracts
            .Include(c => c.CustomerAccount)
            .Include(c => c.Property)
            .Include(c => c.Appointments)
            .FirstOrDefaultAsync(c => c.Id == contractId, ct);

        if (contract is null)
            return CustomerOperationResult.NotFound("Service contract could not be found.");

        if (contract.CustomerAccountId != authenticatedCustomerId)
        {
            await LogDeniedAccessAsync(
                db,
                authenticatedCustomerId,
                "UnauthorizedContractCancellationAttempt",
                nameof(ServiceContract),
                contractId,
                ct);
            return CustomerOperationResult.Forbidden();
        }

        if (!IsCancellableContract(contract.ContractStatus))
        {
            return CustomerOperationResult.ValidationFailure(
                new Dictionary<string, string>(),
                $"Service contracts with status '{contract.ContractStatus}' cannot be cancelled.");
        }

        var config = await db.SystemConfigurations.AsNoTracking().OrderBy(c => c.Id).FirstOrDefaultAsync(ct)
                     ?? new SystemConfiguration();

        var now = timeProvider.GetUtcNow();
        var todayCentral = DateOnly.FromDateTime(BusinessTime.ToCentral(now).DateTime);
        var account = contract.CustomerAccount;
        var anyLastMinute = false;

        foreach (var appt in contract.Appointments.Where(a => IsCancellableAppointment(a.Status)))
        {
            var isLastMinute = appt.ScheduledDate >= todayCentral && IsAppointmentLastMinute(appt, now, config);
            appt.Status = AppointmentStatus.Cancelled;
            appt.CancelledAt = now;
            appt.TriggeredCancellationFee = isLastMinute;
            if (isLastMinute)
                anyLastMinute = true;
        }

        contract.ContractStatus = ServiceContractStatus.Cancelled;

        if (anyLastMinute)
            account.CancellationFeeFlag = true;

        var hasOtherOpenContracts = await db.ServiceContracts.AnyAsync(
            c => c.CustomerAccountId == authenticatedCustomerId
                 && c.Id != contractId
                 && c.ContractStatus != ServiceContractStatus.Cancelled
                 && c.ContractStatus != ServiceContractStatus.Completed,
            ct);

        if (!hasOtherOpenContracts && account.AccountStatus == CustomerAccountStatus.Active)
            account.AccountStatus = CustomerAccountStatus.Prior;

        account.UpdatedAt = now;

        RecordCancellationAuditAndOfficeNotice(
            db,
            now,
            account.EmailAddress,
            "ServiceContractCancelledByCustomer",
            nameof(ServiceContract),
            contract.Id.ToString(),
            $"Cancelled {contract.ServiceCategory} contract at {contract.Property.StreetAddress}. Last-minute fee flagged: {anyLastMinute}.");

        await db.SaveChangesAsync(ct);

        await NotifyOfficeAdminsOfCancellationAsync(
            db,
            $"Customer cancelled {contract.ServiceCategory} contract",
            $"{account.FullName} ({account.EmailAddress}) cancelled their {contract.ServiceCategory} contract at {contract.Property.StreetAddress}. Last-minute fee flagged: {anyLastMinute}.",
            ct);

        var msg = anyLastMinute
            ? $"Service contract cancelled and Office Administration notified. Because an appointment fell within the {config.LastMinuteCancellationCutoffHours}-hour cancellation window, your account has been flagged for a {config.CancellationFeeAmount:C} cancellation fee on your next invoice."
            : "Service contract cancelled with no cancellation fee. Office Administration has been notified.";

        return CustomerOperationResult.Ok(msg);
    }

    private static bool IsCancellableAppointment(AppointmentStatus status) =>
        status is AppointmentStatus.Scheduled
            or AppointmentStatus.RescheduledFridayBuffer
            or AppointmentStatus.Delayed
            or AppointmentStatus.SuspendedServiceHold;

    private static bool IsCancellableContract(ServiceContractStatus status) =>
        status is ServiceContractStatus.Active
            or ServiceContractStatus.OnHold
            or ServiceContractStatus.PendingApproval;

    internal static bool IsAppointmentLastMinute(
        ServiceAppointment appointment,
        DateTimeOffset nowUtc,
        SystemConfiguration config)
    {
        var nowCentral = BusinessTime.ToCentral(nowUtc);
        var todayCentral = DateOnly.FromDateTime(nowCentral.DateTime);

        if (appointment.ScheduledDate <= todayCentral)
            return true;

        var startLocal = appointment.ScheduledDate.ToDateTime(appointment.WindowStart);
        var startUtc = new DateTimeOffset(startLocal, BusinessTime.Central.GetUtcOffset(startLocal));
        var hoursUntil = (startUtc - nowUtc).TotalHours;

        return hoursUntil <= config.LastMinuteCancellationCutoffHours;
    }

    private static void RecordCancellationAuditAndOfficeNotice(
        GrassIsGreenerDbContext db,
        DateTimeOffset timestamp,
        string actorEmail,
        string actionPerformed,
        string targetEntity,
        string targetEntityId,
        string details)
    {
        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = timestamp,
            ActorRole = "Customer",
            ActorIdentifier = actorEmail,
            ActionPerformed = actionPerformed,
            TargetEntity = targetEntity,
            TargetEntityId = targetEntityId,
            AuthorizationOutcome = AuditAuthorizationOutcome.Succeeded,
            Details = details
        });

        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = timestamp,
            ActorRole = "System",
            ActorIdentifier = "CancellationNotificationDispatcher",
            ActionPerformed = "OfficeAdminNotification.Cancellation",
            TargetEntity = targetEntity,
            TargetEntityId = targetEntityId,
            AuthorizationOutcome = AuditAuthorizationOutcome.SystemEvent,
            Details = $"Office Administration notified: {details}"
        });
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

    private async Task NotifyOfficeAdminsOfCancellationAsync(
        GrassIsGreenerDbContext db,
        string subject,
        string body,
        CancellationToken ct)
    {
        var admins = await db.EmployeeAccounts
            .AsNoTracking()
            .Where(e => e.IsActive && e.Role == EmployeeRole.OfficeAdministrator)
            .Select(e => new { e.FullName, e.EmailAddress })
            .ToListAsync(ct);

        if (admins.Count == 0)
            return;

        var outgoing = admins
            .Select(a => new NotificationMessage(
                NotificationRecipientKind.Employee, a.FullName, a.EmailAddress, subject, body))
            .ToList();

        try
        {
            await notifications.SendAsync(outgoing, ct);
        }
        catch
        {
            // Keep cancellation persisted even if the notification outbox fails.
        }
    }
}
