using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>One message for the notification service to deliver.</summary>
public sealed record NotificationMessage(
    NotificationRecipientKind RecipientKind,
    string RecipientName,
    string RecipientEmail,
    string Subject,
    string Body,
    int? WeatherAlertId = null);

public sealed record NotificationBatchResult(int Sent, int Failed)
{
    public int Total => Sent + Failed;
}

/// <summary>
/// Notification service interface (SI-03). All alerts and decision notices go through this so the delivery
/// mechanism can change (SMTP, SMS gateway) without touching business logic.
/// </summary>
public interface INotificationService
{
    Task<NotificationBatchResult> SendAsync(
        IReadOnlyCollection<NotificationMessage> messages, CancellationToken ct = default);
}

/// <summary>
/// Development implementation: there is no external email/SMS gateway yet, so each message is validated and
/// recorded in the <c>NotificationLogs</c> table (the "outbox") and written to the application log. Nothing is
/// actually emailed. Replace with a real gateway-backed implementation when SI-03 is integrated.
/// </summary>
public sealed class OutboxNotificationService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider,
    ILogger<OutboxNotificationService> logger) : INotificationService
{
    public async Task<NotificationBatchResult> SendAsync(
        IReadOnlyCollection<NotificationMessage> messages, CancellationToken ct = default)
    {
        if (messages.Count == 0)
            return new NotificationBatchResult(0, 0);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = timeProvider.GetUtcNow();
        int sent = 0, failed = 0;

        foreach (var message in messages)
        {
            var email = message.RecipientEmail?.Trim() ?? string.Empty;
            var valid = email.Length > 0 && new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email);

            db.NotificationLogs.Add(new NotificationLog
            {
                CreatedAt = now,
                RecipientKind = message.RecipientKind,
                RecipientName = Truncate(message.RecipientName, 150),
                RecipientEmail = Truncate(email, 254),
                Subject = Truncate(message.Subject, 200),
                Body = Truncate(message.Body, 4000),
                Status = valid ? NotificationDispatchStatus.Sent : NotificationDispatchStatus.Failed,
                FailureReason = valid ? null : "Missing or invalid email address.",
                WeatherAlertId = message.WeatherAlertId
            });

            if (valid)
            {
                sent++;
                logger.LogInformation("[Notification outbox] To {Email}: {Subject}", email, message.Subject);
            }
            else
            {
                failed++;
                logger.LogWarning("[Notification outbox] Could not deliver '{Subject}' to {Name}: invalid email.",
                    message.Subject, message.RecipientName);
            }
        }

        await db.SaveChangesAsync(ct);
        return new NotificationBatchResult(sent, failed);
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];
}
