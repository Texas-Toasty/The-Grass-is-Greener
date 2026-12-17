using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>Body of the backup job's POST to /api/backups.</summary>
public sealed record BackupReport(bool Succeeded, string? Details, DateTimeOffset? CompletedAt);

/// <summary>Everything the IT health page shows (FR-08.4).</summary>
public sealed record ItDashboard(
    DateTimeOffset StartedAt,
    TimeSpan Uptime,
    bool DatabaseReachable,
    double? DatabaseLatencyMs,
    long WorkingSetMegabytes,
    RequestMetricsSnapshot Requests,
    BackupRun? LastBackup,
    IReadOnlyList<BackupRun> RecentBackups,
    IReadOnlyList<SecurityAlert> OpenAlerts,
    IReadOnlyList<TechnicalTicket> Tickets,
    IReadOnlyList<AuditLog> RecentSecurityEvents);

/// <summary>
/// System health, security alerts, backup status and support tickets for IT Specialists (FR-08.3, FR-08.4, UC-07,
/// Section 3.2.8.5). Only monitoring and technical records are touched here - IT Specialists have no path to invoices,
/// payments, contracts or request approvals (FR-08.2).
/// </summary>
public class ItMonitoringService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider,
    INotificationService notifications,
    RequestMetrics metrics,
    IOptions<SecurityMonitoringOptions> securityOptions,
    ILogger<ItMonitoringService> logger)
{
    private static readonly EmployeeRole[] ItOnly = [EmployeeRole.ItSpecialist];
    private readonly SecurityMonitoringOptions security = securityOptions.Value;

    // ------------------------------------------------------------------------------------------------------
    // Dashboard (FR-08.4)
    // ------------------------------------------------------------------------------------------------------

    public async Task<StaffOperationResult<ItDashboard>> GetDashboardAsync(int employeeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var it = await StaffAccess.RequireRoleAsync(
            db, timeProvider, employeeId, ItOnly, "ItDashboard.ViewDenied", "SystemHealth", null, ct);
        if (it is null)
            return StaffOperationResult<ItDashboard>.FromFailure(StaffOperationResult.Forbidden());

        var reachable = false;
        double? latency = null;
        try
        {
            var timer = Stopwatch.StartNew();
            reachable = await db.Database.CanConnectAsync(ct);
            timer.Stop();
            if (reachable)
                latency = timer.Elapsed.TotalMilliseconds;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Database connectivity check failed.");
        }

        var backups = await db.BackupRuns.AsNoTracking()
            .OrderByDescending(b => b.CompletedAt).Take(10).ToListAsync(ct);
        var alerts = await db.SecurityAlerts.AsNoTracking()
            .Where(a => a.AcknowledgedAt == null).OrderByDescending(a => a.CreatedAt).Take(50).ToListAsync(ct);
        var tickets = await db.TechnicalTickets.AsNoTracking()
            .Include(t => t.CreatedByEmployee)
            .OrderBy(t => t.Status).ThenByDescending(t => t.CreatedAt).Take(30).ToListAsync(ct);
        var events = await db.AuditLogs.AsNoTracking()
            .Where(a => a.AuthorizationOutcome == AuditAuthorizationOutcome.Denied
                        || a.AuthorizationOutcome == AuditAuthorizationOutcome.FailedAuthentication)
            .OrderByDescending(a => a.Timestamp).Take(15).ToListAsync(ct);

        var now = timeProvider.GetUtcNow();
        var dashboard = new ItDashboard(
            metrics.StartedAt,
            now - metrics.StartedAt,
            reachable,
            latency,
            Environment.WorkingSet / (1024 * 1024),
            metrics.Snapshot(),
            backups.FirstOrDefault(),
            backups,
            alerts,
            tickets,
            events);

        return StaffOperationResult<ItDashboard>.WithData(dashboard);
    }

    // ------------------------------------------------------------------------------------------------------
    // Repeated unauthorized access (FR-08.3, Section 3.2.8.5)
    // ------------------------------------------------------------------------------------------------------

    /// <summary>Records a failed sign-in (unknown or deactivated account) and checks whether it trips the alert.</summary>
    public async Task RecordFailedSignInAsync(
        string identifier, string accountKind, string? ipAddress, CancellationToken ct = default)
    {
        var who = string.IsNullOrWhiteSpace(identifier) ? "(blank)" : identifier.Trim();
        if (who.Length > 254)
            who = who[..254];

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            db.AuditLogs.Add(new AuditLog
            {
                Timestamp = timeProvider.GetUtcNow(),
                ActorRole = "Unknown",
                ActorIdentifier = who,
                ActionPerformed = $"{accountKind}SignInFailed",
                TargetEntity = "Authentication",
                AuthorizationOutcome = AuditAuthorizationOutcome.FailedAuthentication,
                Details = ipAddress is null ? "No matching active account." : $"No matching active account. Client address: {ipAddress}"
            });
            await db.SaveChangesAsync(ct);
        }

        await ScanForRepeatedUnauthorizedAccessAsync(ct);
    }

    /// <summary>
    /// Looks at recent denied and failed-sign-in audit entries. Anyone with at least the configured number of them
    /// inside the window raises one alert to IT (not one per attempt). Called after each failed sign-in and by the
    /// monitoring worker, so denials logged by other services are covered too.
    /// </summary>
    public async Task<int> ScanForRepeatedUnauthorizedAccessAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var now = timeProvider.GetUtcNow();
        var since = now.AddMinutes(-Math.Max(1, security.WindowMinutes));
        var threshold = Math.Max(2, security.FailedAccessThreshold);

        var offenders = await db.AuditLogs.AsNoTracking()
            .Where(a => a.Timestamp >= since
                        && a.ActorIdentifier != null
                        && (a.AuthorizationOutcome == AuditAuthorizationOutcome.Denied
                            || a.AuthorizationOutcome == AuditAuthorizationOutcome.FailedAuthentication))
            .GroupBy(a => a.ActorIdentifier!)
            .Where(g => g.Count() >= threshold)
            .Select(g => new { Identifier = g.Key, Attempts = g.Count() })
            .ToListAsync(ct);

        var raised = 0;
        foreach (var offender in offenders)
        {
            var alreadyAlerted = await db.SecurityAlerts.AnyAsync(
                a => a.AlertType == SecurityAlertType.RepeatedUnauthorizedAccess
                     && a.Subject == offender.Identifier
                     && a.CreatedAt >= since, ct);
            if (alreadyAlerted)
                continue;

            var message = $"{offender.Attempts} denied or failed access attempts by '{offender.Identifier}' " +
                          $"in the last {security.WindowMinutes} minutes.";
            db.SecurityAlerts.Add(new SecurityAlert
            {
                AlertType = SecurityAlertType.RepeatedUnauthorizedAccess,
                Subject = offender.Identifier,
                Message = message,
                CreatedAt = now
            });
            db.AuditLogs.Add(new AuditLog
            {
                Timestamp = now,
                ActorRole = "System",
                ActorIdentifier = "SecurityMonitor",
                ActionPerformed = "SecurityAlert.RepeatedUnauthorizedAccess",
                TargetEntity = "Authentication",
                TargetEntityId = offender.Identifier.Length > 64 ? offender.Identifier[..64] : offender.Identifier,
                AuthorizationOutcome = AuditAuthorizationOutcome.SystemEvent,
                Details = message
            });
            await db.SaveChangesAsync(ct);
            await NotifyItSpecialistsAsync(db, "Security alert: repeated unauthorized access", message, ct);
            raised++;
        }

        return raised;
    }

    // ------------------------------------------------------------------------------------------------------
    // Backups (NFR-03, FR-08.4)
    // ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Records the outcome of a scheduled database backup. A failure raises an alert and notifies every active
    /// IT Specialist immediately.
    /// </summary>
    public async Task RecordBackupResultAsync(
        bool succeeded, string? details, DateTimeOffset? completedAt, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var now = timeProvider.GetUtcNow();
        var trimmed = details is { Length: > 1000 } ? details[..1000] : details;

        db.BackupRuns.Add(new BackupRun { CompletedAt = completedAt ?? now, Succeeded = succeeded, Details = trimmed });
        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = now,
            ActorRole = "System",
            ActorIdentifier = "BackupJob",
            ActionPerformed = succeeded ? "Backup.Succeeded" : "Backup.Failed",
            TargetEntity = "Database",
            AuthorizationOutcome = AuditAuthorizationOutcome.SystemEvent,
            Details = trimmed
        });

        string? alertMessage = null;
        if (!succeeded)
        {
            alertMessage = "The scheduled database backup failed." + (string.IsNullOrWhiteSpace(trimmed) ? "" : " " + trimmed);
            db.SecurityAlerts.Add(new SecurityAlert
            {
                AlertType = SecurityAlertType.BackupFailure,
                Subject = "Database backup",
                Message = alertMessage.Length > 1000 ? alertMessage[..1000] : alertMessage,
                CreatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);

        if (alertMessage is not null)
            await NotifyItSpecialistsAsync(db, "URGENT: database backup failed", alertMessage, ct);
    }

    // ------------------------------------------------------------------------------------------------------
    // Alerts and tickets
    // ------------------------------------------------------------------------------------------------------

    public async Task<StaffOperationResult> AcknowledgeAlertAsync(int employeeId, int alertId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var it = await StaffAccess.RequireRoleAsync(
            db, timeProvider, employeeId, ItOnly, "SecurityAlert.AcknowledgeDenied", nameof(SecurityAlert),
            alertId.ToString(), ct);
        if (it is null)
            return StaffOperationResult.Forbidden();

        var alert = await db.SecurityAlerts.FirstOrDefaultAsync(a => a.Id == alertId, ct);
        if (alert is null)
            return StaffOperationResult.NotFound("Alert could not be found.");
        if (alert.AcknowledgedAt is not null)
            return StaffOperationResult.Ok("That alert was already acknowledged.", alert.Id);

        alert.AcknowledgedAt = timeProvider.GetUtcNow();
        alert.AcknowledgedByEmployeeId = it.Id;
        StaffAccess.Audit(db, timeProvider, it, "SecurityAlert.Acknowledged", nameof(SecurityAlert),
            alert.Id.ToString(), alert.Message);
        await db.SaveChangesAsync(ct);
        return StaffOperationResult.Ok("Alert acknowledged.", alert.Id);
    }

    public async Task<StaffOperationResult> CreateTicketAsync(
        int employeeId, string? title, string? description, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string>();
        var cleanTitle = title?.Trim() ?? string.Empty;
        var cleanDescription = description?.Trim() ?? string.Empty;
        if (cleanTitle.Length == 0)
            errors["Title"] = "Please enter a title.";
        else if (cleanTitle.Length > 150)
            errors["Title"] = "Title must be 150 characters or fewer.";
        if (cleanDescription.Length == 0)
            errors["Description"] = "Please describe the issue.";
        else if (cleanDescription.Length > 2000)
            errors["Description"] = "Description must be 2,000 characters or fewer.";
        if (errors.Count > 0)
            return StaffOperationResult.Invalid(errors);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var it = await StaffAccess.RequireRoleAsync(
            db, timeProvider, employeeId, ItOnly, "TechnicalTicket.CreateDenied", nameof(TechnicalTicket), null, ct);
        if (it is null)
            return StaffOperationResult.Forbidden();

        var ticket = new TechnicalTicket
        {
            Title = cleanTitle,
            Description = cleanDescription,
            CreatedByEmployeeId = it.Id,
            CreatedAt = timeProvider.GetUtcNow()
        };
        db.TechnicalTickets.Add(ticket);
        await db.SaveChangesAsync(ct);

        StaffAccess.Audit(db, timeProvider, it, "TechnicalTicket.Created", nameof(TechnicalTicket),
            ticket.Id.ToString(), cleanTitle);
        await db.SaveChangesAsync(ct);
        return StaffOperationResult.Ok("Ticket created.", ticket.Id);
    }

    public async Task<StaffOperationResult> SetTicketStatusAsync(
        int employeeId, int ticketId, TechnicalTicketStatus status, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(status))
            return StaffOperationResult.RuleViolation("Unknown ticket status.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var it = await StaffAccess.RequireRoleAsync(
            db, timeProvider, employeeId, ItOnly, "TechnicalTicket.UpdateDenied", nameof(TechnicalTicket),
            ticketId.ToString(), ct);
        if (it is null)
            return StaffOperationResult.Forbidden();

        var ticket = await db.TechnicalTickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null)
            return StaffOperationResult.NotFound("Ticket could not be found.");

        ticket.Status = status;
        ticket.ResolvedAt = status == TechnicalTicketStatus.Resolved ? timeProvider.GetUtcNow() : null;
        StaffAccess.Audit(db, timeProvider, it, "TechnicalTicket.StatusChanged", nameof(TechnicalTicket),
            ticket.Id.ToString(), $"Status set to {status}.");
        await db.SaveChangesAsync(ct);
        return StaffOperationResult.Ok($"Ticket marked {status}.", ticket.Id);
    }

    // ------------------------------------------------------------------------------------------------------

    private async Task NotifyItSpecialistsAsync(
        GrassIsGreenerDbContext db, string subject, string body, CancellationToken ct)
    {
        try
        {
            var specialists = await db.EmployeeAccounts.AsNoTracking()
                .Where(e => e.IsActive && e.Role == EmployeeRole.ItSpecialist)
                .Select(e => new { e.FullName, e.EmailAddress })
                .ToListAsync(ct);
            if (specialists.Count == 0)
                return;

            await notifications.SendAsync(
                specialists.Select(s => new NotificationMessage(
                    NotificationRecipientKind.Employee, s.FullName, s.EmailAddress, subject, body)).ToList(),
                ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The alert itself is already saved and shown on the dashboard.
            logger.LogWarning(ex, "IT notification could not be queued.");
        }
    }
}
