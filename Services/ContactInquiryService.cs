using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

public sealed record ContactInquiryView(
    int Id,
    string ReferenceNumber,
    string FullName,
    string EmailAddress,
    string? PhoneNumber,
    string Message,
    DateTimeOffset SubmittedAt,
    ContactInquiryStatus Status,
    string? HandledByName,
    DateTimeOffset? ResolvedAt);

/// <summary>
/// Validates and routes general Contact Us inquiries to Office Administration (FR-01.6, DC-01, KAN-26).
/// </summary>
public class ContactInquiryService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider,
    INotificationService notifications)
{
    public async Task<ContactInquiryResult> SubmitAsync(
        ContactInquirySubmission form,
        CancellationToken ct = default)
    {
        var errors = Validate(form);
        if (errors.Count > 0)
            return ContactInquiryResult.Failure(errors);

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var now = timeProvider.GetUtcNow();
        var reference = await GenerateUniqueReferenceAsync(db, now, ct);
        var cleanPhone = string.IsNullOrWhiteSpace(form.PhoneNumber) ? null : form.PhoneNumber.Trim();

        var inquiry = new ContactInquiry
        {
            ReferenceNumber = reference,
            FullName = form.FullName.Trim(),
            EmailAddress = form.EmailAddress.Trim(),
            PhoneNumber = cleanPhone,
            Message = form.Message.Trim(),
            SubmittedAt = now,
            Status = ContactInquiryStatus.New
        };

        db.ContactInquiries.Add(inquiry);
        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = now,
            ActorRole = "ProspectiveOrCustomer",
            ActorIdentifier = inquiry.EmailAddress,
            ActionPerformed = "ContactInquirySubmitted",
            TargetEntity = nameof(ContactInquiry),
            TargetEntityId = reference,
            AuthorizationOutcome = AuditAuthorizationOutcome.Succeeded,
            Details = "General inquiry routed to Office Administration."
        });

        await db.SaveChangesAsync(ct);

        await NotifyOfficeAdminsAsync(db, inquiry, ct);

        return new ContactInquiryResult
        {
            Success = true,
            ReferenceNumber = reference,
            ConfirmationMessage = "Your inquiry has been routed to Office Administration. We will follow up with you soon."
        };
    }

    public async Task<StaffOperationResult<IReadOnlyList<ContactInquiryView>>> GetForOfficeAsync(
        int employeeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var admin = await StaffAccess.RequireRoleAsync(
            db, timeProvider, employeeId, [EmployeeRole.OfficeAdministrator],
            "ContactInquiry.ViewQueue", nameof(ContactInquiry), null, ct);
        if (admin is null)
            return StaffOperationResult<IReadOnlyList<ContactInquiryView>>.FromFailure(
                StaffOperationResult.Forbidden("Only Office Administrators can view contact inquiries."));

        IReadOnlyList<ContactInquiryView> rows = await db.ContactInquiries
            .AsNoTracking()
            .OrderBy(i => i.Status == ContactInquiryStatus.Resolved)
            .ThenByDescending(i => i.SubmittedAt)
            .Select(i => new ContactInquiryView(
                i.Id,
                i.ReferenceNumber,
                i.FullName,
                i.EmailAddress,
                i.PhoneNumber,
                i.Message,
                i.SubmittedAt,
                i.Status,
                i.HandledByEmployee == null ? null : i.HandledByEmployee.FullName,
                i.ResolvedAt))
            .ToListAsync(ct);

        return StaffOperationResult<IReadOnlyList<ContactInquiryView>>.WithData(rows);
    }

    public async Task<StaffOperationResult> UpdateStatusAsync(
        int employeeId, int inquiryId, ContactInquiryStatus newStatus, CancellationToken ct = default)
    {
        if (newStatus is not (ContactInquiryStatus.InProgress or ContactInquiryStatus.Resolved))
            return StaffOperationResult.RuleViolation("Select a valid inquiry status.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var admin = await StaffAccess.RequireRoleAsync(
            db, timeProvider, employeeId, [EmployeeRole.OfficeAdministrator],
            "ContactInquiry.UpdateStatus", nameof(ContactInquiry), inquiryId.ToString(), ct);
        if (admin is null)
            return StaffOperationResult.Forbidden("Only Office Administrators can update contact inquiries.");

        var inquiry = await db.ContactInquiries.FirstOrDefaultAsync(i => i.Id == inquiryId, ct);
        if (inquiry is null)
            return StaffOperationResult.NotFound("Contact inquiry could not be found.");

        inquiry.Status = newStatus;
        inquiry.HandledByEmployeeId = admin.Id;
        if (newStatus == ContactInquiryStatus.Resolved)
            inquiry.ResolvedAt = timeProvider.GetUtcNow();

        StaffAccess.Audit(db, timeProvider, admin, $"ContactInquiry.{newStatus}",
            nameof(ContactInquiry), inquiry.Id.ToString(),
            $"Inquiry {inquiry.ReferenceNumber} updated to {newStatus}.");
        await db.SaveChangesAsync(ct);
        return StaffOperationResult.Ok($"Inquiry {inquiry.ReferenceNumber} marked {newStatus}.", inquiry.Id);
    }

    private async Task NotifyOfficeAdminsAsync(
        GrassIsGreenerDbContext db, ContactInquiry inquiry, CancellationToken ct)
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
                NotificationRecipientKind.Employee,
                a.FullName,
                a.EmailAddress,
                $"New Contact Inquiry ({inquiry.ReferenceNumber})",
                $"New inquiry from {inquiry.FullName} ({inquiry.EmailAddress}): {inquiry.Message}"))
            .ToList();

        try
        {
            await notifications.SendAsync(outgoing, ct);
        }
        catch
        {
            // Keep the inquiry persisted even if the notification outbox fails.
        }
    }

    private static Dictionary<string, string> Validate(ContactInquirySubmission form)
    {
        var errors = new Dictionary<string, string>();

        if (string.IsNullOrWhiteSpace(form.FullName))
            errors[nameof(ContactInquirySubmission.FullName)] = "Please enter your full name.";
        else if (form.FullName.Trim().Length > 150)
            errors[nameof(ContactInquirySubmission.FullName)] = "Full name must be 150 characters or fewer.";

        var email = form.EmailAddress?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || !new EmailAddressAttribute().IsValid(email))
            errors[nameof(ContactInquirySubmission.EmailAddress)] = "Please enter a valid email address.";

        if (!string.IsNullOrWhiteSpace(form.PhoneNumber) && !IsValidPhone(form.PhoneNumber))
            errors[nameof(ContactInquirySubmission.PhoneNumber)] = "Please enter a valid 10-digit phone number.";

        if (string.IsNullOrWhiteSpace(form.Message))
            errors[nameof(ContactInquirySubmission.Message)] = "Please enter your message.";
        else if (form.Message.Trim().Length > 2000)
            errors[nameof(ContactInquirySubmission.Message)] = "Message must be 2000 characters or fewer.";

        return errors;
    }

    private static bool IsValidPhone(string phone)
    {
        var trimmed = phone.Trim();
        if (trimmed.Length > 25)
            return false;

        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        return digits.Length == 10 || (digits.Length == 11 && digits[0] == '1');
    }

    private static async Task<string> GenerateUniqueReferenceAsync(
        GrassIsGreenerDbContext db,
        DateTimeOffset now,
        CancellationToken ct)
    {
        const string alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var reference = $"CI-{now:yyyyMMdd}-{RandomNumberGenerator.GetString(alphabet, 6)}";
            if (!await db.ContactInquiries.AnyAsync(c => c.ReferenceNumber == reference, ct))
                return reference;
        }

        throw new InvalidOperationException("Could not generate a unique inquiry reference number.");
    }
}
