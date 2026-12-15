using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Validates and routes general Contact Us inquiries to Office Administration (FR-01.6, DC-01, KAN-26).
/// </summary>
public class ContactInquiryService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider)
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

        return new ContactInquiryResult
        {
            Success = true,
            ReferenceNumber = reference,
            ConfirmationMessage = "Your inquiry has been routed to Office Administration. We will follow up with you soon."
        };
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
