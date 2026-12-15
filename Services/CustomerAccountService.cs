using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Manages authenticated customer account profiles, properties, crew instructions, and commercial approval routing
/// while enforcing account-scoped isolation (FR-02.1, FR-02.2, BR-01, BR-02, BR-10, DC-01, SI-01).
/// </summary>
public partial class CustomerAccountService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider)
{
    private static readonly TimeZoneInfo CentralTime = ResolveCentralTime();

    [GeneratedRegex(@"^\d{5}(-\d{4})?$")]
    private static partial Regex ZipRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_\-\.]{4,200}$")]
    private static partial Regex BillingTokenRegex();

    [GeneratedRegex(@"^\d{13,19}$")]
    private static partial Regex RawCardDigitsRegex();

    public async Task<CustomerAccount?> GetCustomerByEmailForSignInAsync(string email, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email))
            return null;

        var normalized = email.Trim();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.CustomerAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.EmailAddress == normalized, ct);
    }

    public async Task<IReadOnlyList<CustomerAccount>> GetDemoAccountsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.CustomerAccounts
            .AsNoTracking()
            .OrderBy(c => c.CustomerType)
            .ThenBy(c => c.FullName)
            .ToListAsync(ct);
    }

    public async Task<CustomerOperationResult<CustomerDashboardData>> GetDashboardAsync(
        int authenticatedCustomerId,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var account = await db.CustomerAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == authenticatedCustomerId, ct);

        if (account is null)
            return CustomerOperationResult<CustomerDashboardData>.NotFound("Customer account could not be found.");

        var properties = await db.Properties
            .AsNoTracking()
            .Include(p => p.ServiceContracts)
            .Where(p => p.CustomerAccountId == authenticatedCustomerId)
            .OrderBy(p => p.Id)
            .ToListAsync(ct);

        var propertyAddresses = properties
            .Select(p => p.StreetAddress)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var commercialRequests = account.CustomerType == CustomerType.Commercial
            ? await db.QuoteRequests
                .AsNoTracking()
                .Where(q => q.RequiresCommercialApproval
                            && (q.EmailAddress == account.EmailAddress
                                || propertyAddresses.Contains(q.PropertyStreetAddress)))
                .OrderByDescending(q => q.SubmittedAt)
                .ToListAsync(ct)
            : [];

        return CustomerOperationResult<CustomerDashboardData>.OkData(
            new CustomerDashboardData(account, properties, commercialRequests));
    }

    public async Task<CustomerOperationResult> UpdateProfileAsync(
        int authenticatedCustomerId,
        CustomerProfileUpdate input,
        CancellationToken ct = default)
    {
        var errors = ValidateProfileInput(input);
        if (errors.Count > 0)
            return CustomerOperationResult.ValidationFailure(errors, "Please correct the highlighted contact or billing fields.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var account = await db.CustomerAccounts
            .FirstOrDefaultAsync(c => c.Id == authenticatedCustomerId, ct);

        if (account is null)
            return CustomerOperationResult.NotFound("Customer account could not be found.");

        var normalizedEmail = input.EmailAddress.Trim();
        var emailInUse = await db.CustomerAccounts
            .AnyAsync(c => c.Id != authenticatedCustomerId && c.EmailAddress == normalizedEmail, ct);

        if (emailInUse)
        {
            errors[nameof(CustomerProfileUpdate.EmailAddress)] =
                "That email address is already associated with another account.";
            return CustomerOperationResult.ValidationFailure(errors);
        }

        var now = timeProvider.GetUtcNow();
        account.FullName = input.FullName.Trim();
        account.PhoneNumber = input.PhoneNumber.Trim();
        account.EmailAddress = normalizedEmail;
        account.BillingProfileReference = input.BillingProfileReference.Trim();
        account.UpdatedAt = now;

        RecordAuditLog(
            db,
            now,
            actorRole: "Customer",
            actorIdentifier: account.EmailAddress,
            actionPerformed: "CustomerProfileUpdated",
            targetEntity: nameof(CustomerAccount),
            targetEntityId: account.Id.ToString(),
            outcome: AuditAuthorizationOutcome.Succeeded,
            details: "Updated permitted contact and billing profile fields.");

        await db.SaveChangesAsync(ct);
        return CustomerOperationResult.Ok("Your contact and billing information has been updated.");
    }

    public async Task<CustomerOperationResult<Property>> GetOwnedPropertyAsync(
        int authenticatedCustomerId,
        int propertyId,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var property = await db.Properties
            .AsNoTracking()
            .Include(p => p.ServiceContracts)
            .FirstOrDefaultAsync(p => p.Id == propertyId, ct);

        if (property is null)
            return CustomerOperationResult<Property>.NotFound("Property could not be found.");

        if (property.CustomerAccountId != authenticatedCustomerId)
        {
            await LogDeniedPropertyAccessAsync(db, authenticatedCustomerId, propertyId, "UnauthorizedPropertyReadAttempt", ct);
            return CustomerOperationResult<Property>.Forbidden();
        }

        return CustomerOperationResult<Property>.OkData(property);
    }

    public async Task<CustomerOperationResult> SavePropertyAsync(
        int authenticatedCustomerId,
        PropertyFormModel input,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var account = await db.CustomerAccounts
            .FirstOrDefaultAsync(c => c.Id == authenticatedCustomerId, ct);

        if (account is null)
            return CustomerOperationResult.NotFound("Customer account could not be found.");

        var errors = await ValidatePropertyInputAsync(db, account, input, ct);
        if (errors.Count > 0)
            return CustomerOperationResult.ValidationFailure(errors, "Please fix the highlighted property fields.");

        var now = timeProvider.GetUtcNow();
        var cleanZip = input.ZipCode.Trim();
        var cleanStreet = input.StreetAddress.Trim();
        var cleanInstructions = string.IsNullOrWhiteSpace(input.SpecialInstructions)
            ? null
            : input.SpecialInstructions.Trim();

        if (input.Id is { } existingId)
        {
            var property = await db.Properties.FirstOrDefaultAsync(p => p.Id == existingId, ct);
            if (property is null)
                return CustomerOperationResult.NotFound("Property could not be found.");

            if (property.CustomerAccountId != authenticatedCustomerId)
            {
                await LogDeniedPropertyAccessAsync(db, authenticatedCustomerId, existingId, "UnauthorizedPropertyUpdateAttempt", ct);
                return CustomerOperationResult.Forbidden();
            }

            property.StreetAddress = cleanStreet;
            property.ZipCode = cleanZip;
            property.ServiceAreaValidated = true;
            property.PropertyType = account.CustomerType == CustomerType.Commercial
                ? input.PropertyType
                : PropertyType.Residential;
            property.SpecialInstructions = cleanInstructions;

            RecordAuditLog(
                db,
                now,
                actorRole: "Customer",
                actorIdentifier: account.EmailAddress,
                actionPerformed: "PropertyUpdated",
                targetEntity: nameof(Property),
                targetEntityId: property.Id.ToString(),
                outcome: AuditAuthorizationOutcome.Succeeded,
                details: "Updated property details and crew instructions.");

            await db.SaveChangesAsync(ct);
            return CustomerOperationResult.Ok("Property details and crew instructions saved.");
        }
        else
        {
            var property = new Property
            {
                CustomerAccountId = authenticatedCustomerId,
                StreetAddress = cleanStreet,
                ZipCode = cleanZip,
                ServiceAreaValidated = true,
                PropertyType = account.CustomerType == CustomerType.Commercial
                    ? input.PropertyType
                    : PropertyType.Residential,
                SpecialInstructions = cleanInstructions
            };

            db.Properties.Add(property);
            await db.SaveChangesAsync(ct);

            RecordAuditLog(
                db,
                now,
                actorRole: "Customer",
                actorIdentifier: account.EmailAddress,
                actionPerformed: "PropertyAdded",
                targetEntity: nameof(Property),
                targetEntityId: property.Id.ToString(),
                outcome: AuditAuthorizationOutcome.Succeeded,
                details: $"Added {property.PropertyType} property at {property.StreetAddress}, {property.ZipCode}.");

            await db.SaveChangesAsync(ct);
            return CustomerOperationResult.Ok("Property added to your account.");
        }
    }

    public async Task<CustomerOperationResult> UpdateCrewInstructionsAsync(
        int authenticatedCustomerId,
        int propertyId,
        string? specialInstructions,
        CancellationToken ct = default)
    {
        var trimmed = string.IsNullOrWhiteSpace(specialInstructions) ? null : specialInstructions.Trim();
        if (trimmed is { Length: > 1000 })
        {
            return CustomerOperationResult.ValidationFailure(
                new Dictionary<string, string>
                {
                    [nameof(PropertyFormModel.SpecialInstructions)] = "Crew instructions must be 1000 characters or fewer."
                });
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var property = await db.Properties
            .Include(p => p.CustomerAccount)
            .FirstOrDefaultAsync(p => p.Id == propertyId, ct);

        if (property is null)
            return CustomerOperationResult.NotFound("Property could not be found.");

        if (property.CustomerAccountId != authenticatedCustomerId)
        {
            await LogDeniedPropertyAccessAsync(db, authenticatedCustomerId, propertyId, "UnauthorizedCrewInstructionUpdateAttempt", ct);
            return CustomerOperationResult.Forbidden();
        }

        property.SpecialInstructions = trimmed;
        RecordAuditLog(
            db,
            timeProvider.GetUtcNow(),
            actorRole: "Customer",
            actorIdentifier: property.CustomerAccount.EmailAddress,
            actionPerformed: "PropertyCrewInstructionsUpdated",
            targetEntity: nameof(Property),
            targetEntityId: property.Id.ToString(),
            outcome: AuditAuthorizationOutcome.Succeeded,
            details: "Updated property-specific crew instructions.");

        await db.SaveChangesAsync(ct);
        return CustomerOperationResult.Ok("Crew instructions updated.");
    }

    public async Task<CustomerOperationResult> DeletePropertyAsync(
        int authenticatedCustomerId,
        int propertyId,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var property = await db.Properties
            .Include(p => p.CustomerAccount)
            .FirstOrDefaultAsync(p => p.Id == propertyId, ct);

        if (property is null)
            return CustomerOperationResult.NotFound("Property could not be found.");

        if (property.CustomerAccountId != authenticatedCustomerId)
        {
            await LogDeniedPropertyAccessAsync(db, authenticatedCustomerId, propertyId, "UnauthorizedPropertyDeleteAttempt", ct);
            return CustomerOperationResult.Forbidden();
        }

        var hasHistory = await db.ServiceContracts.AnyAsync(c => c.PropertyId == propertyId, ct)
                         || await db.ServiceAppointments.AnyAsync(a => a.PropertyId == propertyId, ct);

        if (hasHistory)
        {
            return CustomerOperationResult.ValidationFailure(
                new Dictionary<string, string>(),
                "This property has existing service contracts or appointments and cannot be removed.");
        }

        db.Properties.Remove(property);
        RecordAuditLog(
            db,
            timeProvider.GetUtcNow(),
            actorRole: "Customer",
            actorIdentifier: property.CustomerAccount.EmailAddress,
            actionPerformed: "PropertyRemoved",
            targetEntity: nameof(Property),
            targetEntityId: propertyId.ToString(),
            outcome: AuditAuthorizationOutcome.Succeeded,
            details: $"Removed property at {property.StreetAddress}.");

        await db.SaveChangesAsync(ct);
        return CustomerOperationResult.Ok("Property removed from your account.");
    }

    /// <summary>
    /// Routes commercial pricing or scheduling changes to Office Administration for approval (FR-02.2).
    /// </summary>
    public async Task<CustomerOperationResult> RequestCommercialApprovalAsync(
        int authenticatedCustomerId,
        CommercialApprovalRequestInput input,
        CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string>();
        if (!Enum.IsDefined(input.ServiceCategory))
            errors[nameof(CommercialApprovalRequestInput.ServiceCategory)] = "Please choose a valid service category.";

        if (string.IsNullOrWhiteSpace(input.ChangeDetails))
            errors[nameof(CommercialApprovalRequestInput.ChangeDetails)] =
                "Please describe the commercial pricing or scheduling change requested.";
        else if (input.ChangeDetails.Trim().Length > 900)
            errors[nameof(CommercialApprovalRequestInput.ChangeDetails)] =
                "Request details must be 900 characters or fewer.";

        if (errors.Count > 0)
            return CustomerOperationResult.ValidationFailure(errors);

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var account = await db.CustomerAccounts
            .FirstOrDefaultAsync(c => c.Id == authenticatedCustomerId, ct);

        if (account is null)
            return CustomerOperationResult.NotFound("Customer account could not be found.");

        if (account.CustomerType != CustomerType.Commercial)
        {
            return CustomerOperationResult.Forbidden(
                "Only Commercial / Property Owner accounts submit commercial pricing and scheduling approval requests.");
        }

        var property = await db.Properties.FirstOrDefaultAsync(p => p.Id == input.PropertyId, ct);
        if (property is null)
            return CustomerOperationResult.NotFound("Selected property could not be found.");

        if (property.CustomerAccountId != authenticatedCustomerId)
        {
            await LogDeniedPropertyAccessAsync(db, authenticatedCustomerId, input.PropertyId, "UnauthorizedCommercialApprovalRequestAttempt", ct);
            return CustomerOperationResult.Forbidden();
        }

        var config = await db.SystemConfigurations.OrderBy(c => c.Id).FirstOrDefaultAsync(ct)
                     ?? new SystemConfiguration();

        var now = timeProvider.GetUtcNow();
        var (inBusinessHours, deadline) = GetBusinessHourSla(now, config);
        var referenceNumber = await GenerateUniqueQuoteReferenceAsync(db, now, ct);

        var approvalRequest = new QuoteRequest
        {
            ReferenceNumber = referenceNumber,
            RequesterName = account.FullName,
            PhoneNumber = account.PhoneNumber,
            EmailAddress = account.EmailAddress,
            PropertyStreetAddress = property.StreetAddress,
            PropertyZipCode = property.ZipCode,
            PropertyType = PropertyType.Commercial,
            ServiceAreaValidated = property.ServiceAreaValidated,
            PropertyNotes = $"[Commercial Pricing/Schedule Request] {input.ChangeDetails.Trim()}",
            RequestedServiceCategory = input.ServiceCategory,
            ContractType = input.ServiceCategory is ServiceCategory.Mowing or ServiceCategory.SnowRemoval
                ? ContractTermType.SeasonalRecurring
                : ContractTermType.LandscapingProjectScope,
            SubmittedAt = now,
            BusinessDaySlaDeadline = deadline,
            SlaStatus = inBusinessHours ? QuoteSlaStatus.PendingSameDay : QuoteSlaStatus.NotApplicable,
            ReviewStatus = QuoteReviewStatus.PendingOfficeReview,
            RequiresCommercialApproval = true
        };

        db.QuoteRequests.Add(approvalRequest);

        RecordAuditLog(
            db,
            now,
            actorRole: "Customer",
            actorIdentifier: account.EmailAddress,
            actionPerformed: "CommercialApprovalRequested",
            targetEntity: nameof(QuoteRequest),
            targetEntityId: referenceNumber,
            outcome: AuditAuthorizationOutcome.Succeeded,
            details: $"Routed commercial pricing/scheduling change for property #{property.Id} ({property.StreetAddress}) to Office Administration.");

        await db.SaveChangesAsync(ct);

        return CustomerOperationResult.Ok(
            $"Commercial pricing/scheduling request submitted for Office Administration approval (Reference: {referenceNumber}).",
            referenceNumber);
    }

    private static Dictionary<string, string> ValidateProfileInput(CustomerProfileUpdate input)
    {
        var errors = new Dictionary<string, string>();

        if (string.IsNullOrWhiteSpace(input.FullName))
            errors[nameof(CustomerProfileUpdate.FullName)] = "Please enter your full name.";
        else if (input.FullName.Trim().Length > 150)
            errors[nameof(CustomerProfileUpdate.FullName)] = "Full name must be 150 characters or fewer.";

        var phone = input.PhoneNumber?.Trim() ?? string.Empty;
        if (!IsValidPhone(phone))
            errors[nameof(CustomerProfileUpdate.PhoneNumber)] = "Please enter a valid 10-digit phone number.";

        var email = input.EmailAddress?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || !new EmailAddressAttribute().IsValid(email))
            errors[nameof(CustomerProfileUpdate.EmailAddress)] = "Please enter a valid email address.";

        var billingRef = input.BillingProfileReference?.Trim() ?? string.Empty;
        if (!IsValidBillingProfileReference(billingRef))
        {
            errors[nameof(CustomerProfileUpdate.BillingProfileReference)] =
                "Please enter a valid payment profile reference (e.g., pm_visa_4242). Do not enter raw card numbers or CVVs.";
        }

        return errors;
    }

    private static async Task<Dictionary<string, string>> ValidatePropertyInputAsync(
        GrassIsGreenerDbContext db,
        CustomerAccount account,
        PropertyFormModel input,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();

        if (string.IsNullOrWhiteSpace(input.StreetAddress))
            errors[nameof(PropertyFormModel.StreetAddress)] = "Please enter the property street address.";
        else if (input.StreetAddress.Trim().Length > 200)
            errors[nameof(PropertyFormModel.StreetAddress)] = "Street address must be 200 characters or fewer.";

        var zip = input.ZipCode?.Trim() ?? string.Empty;
        if (!ZipRegex().IsMatch(zip))
        {
            errors[nameof(PropertyFormModel.ZipCode)] = "Please enter a valid 5-digit ZIP code (e.g., 58102).";
        }
        else
        {
            var zip5 = zip[..5];
            var inServiceArea = await db.ApprovedServiceZipCodes
                .AnyAsync(z => z.IsActive && z.ZipCode == zip5, ct);
            if (!inServiceArea)
            {
                errors[nameof(PropertyFormModel.ZipCode)] =
                    "Sorry, services are restricted to the approved Fargo-Moorhead service area.";
            }
        }

        if (!Enum.IsDefined(input.PropertyType))
        {
            errors[nameof(PropertyFormModel.PropertyType)] = "Please choose a valid property type.";
        }
        else if (account.CustomerType == CustomerType.Residential && input.PropertyType == PropertyType.Commercial)
        {
            errors[nameof(PropertyFormModel.PropertyType)] =
                "Residential accounts can only register residential properties.";
        }

        if (!string.IsNullOrWhiteSpace(input.SpecialInstructions) && input.SpecialInstructions.Trim().Length > 1000)
        {
            errors[nameof(PropertyFormModel.SpecialInstructions)] =
                "Crew instructions must be 1000 characters or fewer.";
        }

        return errors;
    }

    internal static bool IsValidPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
            return false;

        var trimmed = phone.Trim();
        if (trimmed.Length > 25)
            return false;

        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        return digits.Length == 10 || (digits.Length == 11 && digits[0] == '1');
    }

    internal static bool IsValidBillingProfileReference(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return false;

        var trimmed = reference.Trim();
        if (RawCardDigitsRegex().IsMatch(trimmed))
            return false;

        if (trimmed.Length <= 4 && trimmed.All(char.IsDigit))
            return false;

        return BillingTokenRegex().IsMatch(trimmed);
    }

    private async Task LogDeniedPropertyAccessAsync(
        GrassIsGreenerDbContext db,
        int authenticatedCustomerId,
        int targetPropertyId,
        string actionPerformed,
        CancellationToken ct)
    {
        var actorEmail = await db.CustomerAccounts
            .AsNoTracking()
            .Where(c => c.Id == authenticatedCustomerId)
            .Select(c => c.EmailAddress)
            .FirstOrDefaultAsync(ct);

        RecordAuditLog(
            db,
            timeProvider.GetUtcNow(),
            actorRole: "Customer",
            actorIdentifier: actorEmail ?? $"CustomerId:{authenticatedCustomerId}",
            actionPerformed: actionPerformed,
            targetEntity: nameof(Property),
            targetEntityId: targetPropertyId.ToString(),
            outcome: AuditAuthorizationOutcome.Denied,
            details: $"Blocked cross-account access attempt by customer #{authenticatedCustomerId} on property #{targetPropertyId}.");

        await db.SaveChangesAsync(ct);
    }

    private static void RecordAuditLog(
        GrassIsGreenerDbContext db,
        DateTimeOffset timestamp,
        string actorRole,
        string? actorIdentifier,
        string actionPerformed,
        string targetEntity,
        string? targetEntityId,
        AuditAuthorizationOutcome outcome,
        string? details)
    {
        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = timestamp,
            ActorRole = actorRole,
            ActorIdentifier = actorIdentifier,
            ActionPerformed = actionPerformed,
            TargetEntity = targetEntity,
            TargetEntityId = targetEntityId,
            AuthorizationOutcome = outcome,
            Details = details
        });
    }

    private static (bool InBusinessHours, DateTimeOffset? Deadline) GetBusinessHourSla(
        DateTimeOffset nowUtc,
        SystemConfiguration config)
    {
        var local = TimeZoneInfo.ConvertTime(nowUtc, CentralTime);
        var isBusinessDay = local.DayOfWeek is >= DayOfWeek.Monday and <= DayOfWeek.Friday;
        var timeOfDay = TimeOnly.FromTimeSpan(local.TimeOfDay);

        if (!isBusinessDay || timeOfDay < config.BusinessHoursStart || timeOfDay >= config.BusinessHoursEnd)
            return (false, null);

        var endLocal = local.Date + config.BusinessHoursEnd.ToTimeSpan();
        var deadline = new DateTimeOffset(endLocal, CentralTime.GetUtcOffset(endLocal));
        return (true, deadline);
    }

    private static async Task<string> GenerateUniqueQuoteReferenceAsync(
        GrassIsGreenerDbContext db,
        DateTimeOffset now,
        CancellationToken ct)
    {
        const string alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var reference = $"CR-{now:yyyyMMdd}-{RandomNumberGenerator.GetString(alphabet, 6)}";
            if (!await db.QuoteRequests.AnyAsync(q => q.ReferenceNumber == reference, ct))
                return reference;
        }

        throw new InvalidOperationException("Could not generate a unique commercial approval reference number.");
    }

    private static TimeZoneInfo ResolveCentralTime()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Chicago"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time"); }
    }
}
