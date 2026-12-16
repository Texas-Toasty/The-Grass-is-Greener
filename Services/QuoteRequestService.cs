using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Validates and stores public quote requests (FR-01.2 to FR-01.5, UC-01).
/// Enforces BR-01 (valid contact info), BR-02 (service area), BR-03 (seasonal contracts)
/// and BR-06 (same-business-day follow-up flag) on the server.
/// </summary>
public class QuoteRequestService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider,
    INotificationService notifications)
{
    private static readonly TimeZoneInfo CentralTime = ResolveCentralTime();

    /// <summary>Mowing and snow removal may only be requested as recurring seasonal contracts (BR-03).</summary>
    public static bool RequiresSeasonalContract(ServiceCategory category) =>
        category is ServiceCategory.Mowing or ServiceCategory.SnowRemoval;

    public async Task<QuoteSubmissionResult> SubmitAsync(QuoteSubmission form, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string>();

        // BR-01: required contact fields, re-checked server-side.
        var fullName = form.FullName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(fullName))
            errors[nameof(QuoteSubmission.FullName)] = "Please enter your full name.";
        else if (fullName.Length > 150)
            errors[nameof(QuoteSubmission.FullName)] = "Full name must be 150 characters or fewer.";

        var phone = form.PhoneNumber?.Trim() ?? string.Empty;
        if (!IsValidPhone(phone) || phone.Length > 25)
            errors[nameof(QuoteSubmission.PhoneNumber)] = "Please enter a valid 10-digit phone number.";

        var email = form.EmailAddress?.Trim() ?? string.Empty;
        if (!IsValidEmail(email) || email.Length > 254)
            errors[nameof(QuoteSubmission.EmailAddress)] = "Please enter a valid email address.";

        var streetAddress = form.StreetAddress?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(streetAddress))
            errors[nameof(QuoteSubmission.StreetAddress)] = "Please enter the property street address.";
        else if (streetAddress.Length > 200)
            errors[nameof(QuoteSubmission.StreetAddress)] = "Street address must be 200 characters or fewer.";

        var zip = form.ZipCode?.Trim() ?? string.Empty;
        var zipIsWellFormed = zip.Length is >= 5 and <= 10
                              && zip[..5].All(char.IsDigit)
                              && (zip.Length == 5 || (zip.Length == 10 && zip[5] == '-' && zip[6..].All(char.IsDigit)));
        if (!zipIsWellFormed)
            errors[nameof(QuoteSubmission.ZipCode)] = "Please enter a valid 5-digit or ZIP+4 code.";

        if (!string.IsNullOrWhiteSpace(form.PropertyNotes) && form.PropertyNotes.Trim().Length > 2000)
            errors[nameof(QuoteSubmission.PropertyNotes)] = "Property notes must be 2,000 characters or fewer.";

        // BR-03: no one-time mowing / snow removal bookings.
        if (RequiresSeasonalContract(form.ServiceCategory) && !form.AcceptsSeasonalContract)
            errors[nameof(QuoteSubmission.AcceptsSeasonalContract)] =
                "Mowing and snow removal are only offered as recurring seasonal contracts. Please agree to a seasonal contract to continue.";

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // BR-02: Fargo-Moorhead service area (configurable zip list, NFR-06).
        if (zipIsWellFormed)
        {
            var zip5 = zip[..5];
            var inArea = await db.ApprovedServiceZipCodes
                .AnyAsync(z => z.IsActive && z.ZipCode == zip5, ct);
            if (!inArea)
                errors[nameof(QuoteSubmission.ZipCode)] =
                    "Sorry, we only serve the Fargo-Moorhead area, and this ZIP code is outside it.";
        }

        if (errors.Count > 0)
            return QuoteSubmissionResult.Failure(errors);

        var config = await db.SystemConfigurations.OrderBy(c => c.Id).FirstOrDefaultAsync(ct)
                     ?? new SystemConfiguration();

        var now = timeProvider.GetUtcNow();
        var (inBusinessHours, deadline) = GetBusinessHourSla(now, config);

        var request = new QuoteRequest
        {
            ReferenceNumber = await GenerateUniqueReferenceAsync(db, now, ct),
            RequesterName = fullName,
            PhoneNumber = phone,
            EmailAddress = email,
            PropertyStreetAddress = streetAddress,
            PropertyZipCode = zip,
            PropertyType = form.PropertyType,
            ServiceAreaValidated = true,
            PropertyNotes = string.IsNullOrWhiteSpace(form.PropertyNotes) ? null : form.PropertyNotes.Trim(),
            RequestedServiceCategory = form.ServiceCategory,
            ContractType = RequiresSeasonalContract(form.ServiceCategory)
                ? ContractTermType.SeasonalRecurring
                : ContractTermType.LandscapingProjectScope,
            SubmittedAt = now,
            BusinessDaySlaDeadline = deadline,
            SlaStatus = inBusinessHours ? QuoteSlaStatus.PendingSameDay : QuoteSlaStatus.NotApplicable,
            ReviewStatus = QuoteReviewStatus.PendingOfficeReview,
            // FR-02.2 / UC-01 4a: commercial pricing and scheduling need Office Administrator approval.
            RequiresCommercialApproval = form.PropertyType == PropertyType.Commercial
        };

        db.QuoteRequests.Add(request);
        await db.SaveChangesAsync(ct);

        var followUp = deadline is { } d
            ? $"Because you submitted during business hours, our office will contact you by " +
              $"{TimeZoneInfo.ConvertTime(d, CentralTime):h:mm tt} Central today."
            : "Our office will contact you on the next business day.";

        try
        {
            await notifications.SendAsync(
                [new NotificationMessage(
                    NotificationRecipientKind.Customer,
                    request.RequesterName,
                    request.EmailAddress,
                    $"Quote Request Received ({request.ReferenceNumber})",
                    $"Hello {request.RequesterName},\n\nWe received your quote request ({request.ReferenceNumber}) for " +
                    $"{QuoteDisplay.ServiceLabel(request.RequestedServiceCategory)} at {request.PropertyStreetAddress}. {followUp}\n\nThe Grass is Greener")],
                ct);
        }
        catch
        {
            // Keep the persisted quote request even if the notification outbox fails.
        }

        return new QuoteSubmissionResult
        {
            Success = true,
            ReferenceNumber = request.ReferenceNumber,
            FollowUpMessage = followUp
        };
    }

    /// <summary>
    /// BR-06 / FR-01.5: requests submitted during business hours (Mon-Fri, configured hours, Central Time)
    /// get a same-day deadline at the end of business hours. Office staff work Fridays even though routine
    /// crew appointments do not (Friday is the weather buffer, BR-04), so Friday counts as a business day here.
    /// </summary>
    internal static (bool InBusinessHours, DateTimeOffset? Deadline) GetBusinessHourSla(
        DateTimeOffset nowUtc, SystemConfiguration config)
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

    private static bool IsValidPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return false;
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        return digits.Length == 10 || (digits.Length == 11 && digits[0] == '1');
    }

    private static bool IsValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;
        return new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email.Trim());
    }

    private static async Task<string> GenerateUniqueReferenceAsync(
        GrassIsGreenerDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        // Unambiguous characters only (no 0/O, 1/I/L) so references are easy to read over the phone.
        const string alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var reference = $"Q-{now:yyyyMMdd}-{RandomNumberGenerator.GetString(alphabet, 6)}";
            if (!await db.QuoteRequests.AnyAsync(q => q.ReferenceNumber == reference, ct))
                return reference;
        }
        throw new InvalidOperationException("Could not generate a unique quote reference number.");
    }

    private static TimeZoneInfo ResolveCentralTime()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Chicago"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time"); }
    }
}
