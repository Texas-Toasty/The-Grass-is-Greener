using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

public sealed record CrewJobView(
    int Id, DateOnly ScheduledDate, TimeOnly WindowStart, TimeOnly WindowEnd,
    string Address, string ZipCode, ServiceCategory ServiceType, string? Instructions,
    AppointmentStatus Status, string? Notes, DateTimeOffset? CompletedAt,
    string CustomerName, string CustomerEmail, int? AssignedCrewMemberId, string? AssignedCrewMemberName,
    CustomerAccountStatus AccountStatus);

public sealed record CrewMemberOption(int Id, string Name);
public sealed record CrewReportView(int Id, string SubmittedBy, CrewReportCategory Category, string Details,
    DateTimeOffset SubmittedAt, string? RelatedAddress, string? SubjectEmployee, ReportReviewStatus ReviewStatus,
    string? ReviewNotes, DateTimeOffset? ReviewedAt);
public sealed record CompletedJobNoticeView(int Id, string Address, string CustomerName, string CustomerEmail,
    DateTimeOffset? CompletedAt, string? Notes, NotificationDispatchStatus? LatestNoticeStatus, string? LatestNoticeFailure);
public sealed record ServiceHoldAccountView(int Id, string CustomerName, string EmailAddress, int HeldJobCount);

/// <summary>Role-checked field operations for US-11 through US-14.</summary>
public sealed class CrewOperationsService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider,
    INotificationService notifications)
{
    private static NotificationMessage CompletionNotice(ServiceAppointment job, string address) => new(
        NotificationRecipientKind.Customer,
        job.ServiceContract.CustomerAccount.FullName,
        job.ServiceContract.CustomerAccount.EmailAddress,
        "Your service has been completed",
        $"Hello {job.ServiceContract.CustomerAccount.FullName}, your {job.ServiceContract.ServiceCategory} service at {address} " +
        $"scheduled for {job.ScheduledDate:D} has been completed. Thank you for choosing The Grass is Greener.");

    public async Task<IReadOnlyList<CrewJobView>> GetMemberJobsAsync(int employeeId, DateOnly? date = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await db.EmployeeAccounts.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId && e.IsActive && e.Role == EmployeeRole.CrewMember, ct);
        if (employee is null) return [];
        return await BuildJobs(db.ServiceAppointments.AsNoTracking()
            .Where(a => a.AssignedCrewMemberId == employeeId && a.Status != AppointmentStatus.Cancelled
                && a.ServiceContract.ContractStatus == ServiceContractStatus.Active), date, ct);
    }

    public async Task<IReadOnlyList<CrewJobView>> GetLeaderJobsAsync(int employeeId, DateOnly? date = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var leaderOk = await db.EmployeeAccounts.AnyAsync(
            e => e.Id == employeeId && e.IsActive && e.Role == EmployeeRole.CrewLeader, ct);
        if (!leaderOk) return [];
        var crewId = await db.Crews.Where(c => c.CrewLeaderId == employeeId).Select(c => (int?)c.Id).FirstOrDefaultAsync(ct);
        if (crewId is null) return [];
        return await BuildJobs(db.ServiceAppointments.AsNoTracking().Where(a => a.AssignedCrewId == crewId && a.Status != AppointmentStatus.Cancelled
                && a.ServiceContract.ContractStatus == ServiceContractStatus.Active), date, ct);
    }

    private static async Task<IReadOnlyList<CrewJobView>> BuildJobs(IQueryable<ServiceAppointment> query, DateOnly? date, CancellationToken ct)
    {
        if (date.HasValue) query = query.Where(a => a.ScheduledDate == date.Value);
        return await query.OrderBy(a => a.ScheduledDate).ThenBy(a => a.WindowStart)
            .Select(a => new CrewJobView(a.Id, a.ScheduledDate, a.WindowStart, a.WindowEnd,
                a.Property.StreetAddress, a.Property.ZipCode, a.ServiceContract.ServiceCategory,
                a.Property.SpecialInstructions, a.Status, a.CrewNotes, a.CompletedAt,
                a.ServiceContract.CustomerAccount.FullName, a.ServiceContract.CustomerAccount.EmailAddress,
                a.AssignedCrewMemberId, a.AssignedCrewMember == null ? null : a.AssignedCrewMember.FullName,
                a.ServiceContract.CustomerAccount.AccountStatus))
            .ToListAsync(ct);
    }

    public async Task<(bool Success, string Message)> UpdateJobAsync(int employeeId, EmployeeRole role, int appointmentId,
        AppointmentStatus status, string? notes, CancellationToken ct = default)
    {
        if (status is not (AppointmentStatus.Scheduled or AppointmentStatus.InProgress or AppointmentStatus.Completed or AppointmentStatus.Delayed))
            return (false, "That status is not available for crew updates.");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await db.EmployeeAccounts.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId && e.IsActive, ct);
        if (employee is null || employee.Role != role || role is not (EmployeeRole.CrewMember or EmployeeRole.CrewLeader))
            return (false, "Your staff account is not authorized to update jobs.");
        var job = await db.ServiceAppointments.Include(a => a.Property).Include(a => a.ServiceContract).ThenInclude(c => c.CustomerAccount)
            .FirstOrDefaultAsync(a => a.Id == appointmentId, ct);
        if (job is null) return (false, "Job not found.");
        var allowed = role == EmployeeRole.CrewMember
            ? job.AssignedCrewMemberId == employeeId
            : await db.Crews.AnyAsync(c => c.Id == job.AssignedCrewId && c.CrewLeaderId == employeeId, ct);
        if (!allowed) return (false, "You can only update jobs assigned to you or your crew.");
        if (job.ServiceContract.CustomerAccount.AccountStatus == CustomerAccountStatus.ServiceHold
            || job.Status == AppointmentStatus.SuspendedServiceHold)
            return (false, "This account is on Service Hold. Office Administration must clear the hold before service can resume.");
        if (job.ServiceContract.ContractStatus != ServiceContractStatus.Active)
            return (false, "This appointment is not attached to an active service contract.");
        if (job.Status == AppointmentStatus.Completed)
            return (false, "Completed jobs cannot be modified by crew.");
        if (job.Status == AppointmentStatus.Cancelled)
            return (false, "Cancelled jobs cannot be updated.");
        if (status == AppointmentStatus.Completed && string.IsNullOrWhiteSpace(notes))
            return (false, "Add completion notes before marking this job completed.");
        job.Status = status;
        job.CrewNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        var completed = status == AppointmentStatus.Completed;
        if (completed) job.CompletedAt = timeProvider.GetUtcNow();
        await db.SaveChangesAsync(ct);
        if (!completed) return (true, "Job status updated.");

        // US-12: notify the customer through the notification service (SI-03). The job stays completed even if
        // delivery fails; Office Administration can see the failure and retry from /office/crew.
        NotificationBatchResult batch;
        try
        {
            batch = await notifications.SendAsync([CompletionNotice(job, job.Property.StreetAddress)], ct);
        }
        catch
        {
            batch = new NotificationBatchResult(0, 1);
        }

        if (batch.Failed > 0)
        {
            await NotifyOfficeAdminsAsync(
                db,
                "Completion notification failed",
                $"Completion notice for job #{job.Id} at {job.Property.StreetAddress} ({job.ServiceContract.CustomerAccount.FullName}) failed to deliver.",
                ct);
        }

        db.AuditLogs.Add(new AuditLog { ActorEmployeeId = employeeId, ActorIdentifier = employee.EmailAddress,
            ActorRole = role.ToString(),
            ActionPerformed = batch.Failed == 0 ? "CustomerCompletionNotificationSent" : "CustomerCompletionNotificationFailed",
            TargetEntity = nameof(ServiceAppointment), TargetEntityId = job.Id.ToString(),
            AuthorizationOutcome = AuditAuthorizationOutcome.SystemEvent,
            Details = batch.Failed == 0
                ? $"Completion notice recorded for {job.ServiceContract.CustomerAccount.EmailAddress}."
                : $"Completion notice could not be delivered to {job.ServiceContract.CustomerAccount.EmailAddress}." });
        await db.SaveChangesAsync(ct);
        return (true, batch.Failed == 0
            ? "Job completed and the customer completion notice was sent."
            : "Job completed, but the customer notice could not be delivered (missing or invalid email). Office Administration has been alerted to retry.");
    }

    public async Task<IReadOnlyList<CrewMemberOption>> GetLeaderCrewMembersAsync(int leaderId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var leaderOk = await db.EmployeeAccounts.AnyAsync(
            e => e.Id == leaderId && e.IsActive && e.Role == EmployeeRole.CrewLeader, ct);
        if (!leaderOk) return [];
        var crewId = await db.Crews.Where(c => c.CrewLeaderId == leaderId).Select(c => (int?)c.Id).FirstOrDefaultAsync(ct);
        if (crewId is null) return [];
        return await db.EmployeeAccounts.AsNoTracking().Where(e => e.IsActive && e.Role == EmployeeRole.CrewMember && e.AssignedCrewId == crewId)
            .OrderBy(e => e.FullName).Select(e => new CrewMemberOption(e.Id, e.FullName)).ToListAsync(ct);
    }

    public async Task<(bool Success, string Message)> AssignMemberAsync(int leaderId, int appointmentId, int? memberId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var leader = await db.EmployeeAccounts.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == leaderId && e.IsActive && e.Role == EmployeeRole.CrewLeader, ct);
        if (leader is null) return (false, "Only an active Crew Leader can assign crew members.");
        var crew = await db.Crews.FirstOrDefaultAsync(c => c.CrewLeaderId == leaderId, ct);
        if (crew is null) return (false, "No crew is assigned to this Crew Leader.");
        var job = await db.ServiceAppointments
            .Include(a => a.ServiceContract).ThenInclude(c => c.CustomerAccount)
            .FirstOrDefaultAsync(a => a.Id == appointmentId && a.AssignedCrewId == crew.Id, ct);
        if (job is null) return (false, "You can only assign jobs already belonging to your crew. External crew transfers require Office Administrator authorization.");
        if (job.ServiceContract.CustomerAccount.AccountStatus == CustomerAccountStatus.ServiceHold
            || job.Status == AppointmentStatus.SuspendedServiceHold)
            return (false, "Cannot assign a job while the customer account is on Service Hold.");
        if (job.ServiceContract.ContractStatus != ServiceContractStatus.Active
            || job.Status is AppointmentStatus.Completed or AppointmentStatus.Cancelled)
            return (false, $"Cannot reassign a job with status {job.Status}.");
        if (memberId.HasValue)
        {
            if (!await db.EmployeeAccounts.AnyAsync(e => e.Id == memberId && e.IsActive && e.Role == EmployeeRole.CrewMember && e.AssignedCrewId == crew.Id, ct))
                return (false, "Select an active member of your own crew.");
            var conflict = await db.ServiceAppointments.AnyAsync(
                a => a.Id != job.Id
                     && a.AssignedCrewMemberId == memberId
                     && a.ScheduledDate == job.ScheduledDate
                     && a.Status != AppointmentStatus.Cancelled
                     && a.WindowStart < job.WindowEnd
                     && job.WindowStart < a.WindowEnd,
                ct);
            if (conflict)
                return (false, "That crew member is already assigned to an overlapping appointment.");
        }
        job.AssignedCrewMemberId = memberId;
        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = timeProvider.GetUtcNow(),
            ActorEmployeeId = leaderId,
            ActorIdentifier = leader.EmailAddress,
            ActorRole = leader.Role.ToString(),
            ActionPerformed = "CrewMemberAssigned",
            TargetEntity = nameof(ServiceAppointment),
            TargetEntityId = job.Id.ToString(),
            AuthorizationOutcome = AuditAuthorizationOutcome.Succeeded,
            Details = memberId.HasValue ? $"Assigned crew member #{memberId} to appointment #{job.Id}." : $"Cleared member assignment on appointment #{job.Id}."
        });
        await db.SaveChangesAsync(ct);
        return (true, "Crew assignment saved.");
    }

    public async Task<(bool Success, string Message)> SubmitReportAsync(int employeeId, EmployeeRole role,
        CrewReportCategory category, string details, int? appointmentId = null, int? subjectEmployeeId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(details) || details.Trim().Length > 2000) return (false, "Enter report details (up to 2,000 characters).");
        if (category is not (CrewReportCategory.EquipmentIssue or CrewReportCategory.PropertyDamage or CrewReportCategory.SafetyConcern or CrewReportCategory.CrewMemberReport))
            return (false, "Select a supported operational report category.");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await db.EmployeeAccounts.FirstOrDefaultAsync(e => e.Id == employeeId && e.IsActive && e.Role == role, ct);
        if (employee is null || role is not (EmployeeRole.CrewLeader or EmployeeRole.CrewMember)) return (false, "Your staff account cannot submit crew reports.");
        if (appointmentId.HasValue)
        {
            var job = await db.ServiceAppointments.FirstOrDefaultAsync(a => a.Id == appointmentId, ct);
            if (job is null) return (false, "Related job not found.");
            var allowed = role == EmployeeRole.CrewMember ? job.AssignedCrewMemberId == employeeId
                : await db.Crews.AnyAsync(c => c.Id == job.AssignedCrewId && c.CrewLeaderId == employeeId, ct);
            if (!allowed) return (false, "You may only attach reports to your own assigned jobs or crew jobs.");
        }
        if (category == CrewReportCategory.CrewMemberReport)
        {
            var leaderCrewId = role == EmployeeRole.CrewLeader
                ? await db.Crews.Where(c => c.CrewLeaderId == employeeId).Select(c => (int?)c.Id).FirstOrDefaultAsync(ct)
                : null;
            if (role != EmployeeRole.CrewLeader || !subjectEmployeeId.HasValue || leaderCrewId is null
                || !await db.EmployeeAccounts.AnyAsync(e => e.Id == subjectEmployeeId && e.IsActive && e.Role == EmployeeRole.CrewMember && e.AssignedCrewId == leaderCrewId, ct))
                return (false, "Crew performance reports must identify an active member of your own crew.");
        }
        else
        {
            subjectEmployeeId = null;
        }
        var report = new CrewReport
        {
            SubmittedByEmployeeId = employeeId,
            Category = category,
            Details = details.Trim(),
            ServiceAppointmentId = appointmentId,
            SubjectEmployeeId = subjectEmployeeId,
            SubmittedAt = timeProvider.GetUtcNow(),
            ReviewStatus = ReportReviewStatus.Pending
        };
        db.CrewReports.Add(report);
        await db.SaveChangesAsync(ct);

        await NotifyOfficeAdminsAsync(
            db,
            $"New crew report: {category}",
            $"{employee.FullName} submitted a {category} report (#{report.Id}).",
            ct);

        return (true, "Report submitted to Office Administration.");
    }

    public async Task<IReadOnlyList<ServiceHoldAccountView>> GetServiceHoldAccountsAsync(int employeeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await IsActiveOfficeAdminAsync(db, employeeId, ct)) return [];
        return await db.CustomerAccounts.AsNoTracking().Where(a => a.AccountStatus == CustomerAccountStatus.ServiceHold)
            .OrderBy(a => a.FullName).Select(a => new ServiceHoldAccountView(a.Id, a.FullName, a.EmailAddress,
                a.ServiceContracts.SelectMany(c => c.Appointments).Count(j => j.Status == AppointmentStatus.SuspendedServiceHold))).ToListAsync(ct);
    }

    public async Task<(bool Success, string Message)> ClearServiceHoldAsync(int employeeId, int accountId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var admin = await db.EmployeeAccounts.FirstOrDefaultAsync(e => e.Id == employeeId && e.IsActive && e.Role == EmployeeRole.OfficeAdministrator, ct);
        if (admin is null) return (false, "Only Office Administration can clear a Service Hold.");
        var account = await db.CustomerAccounts.FirstOrDefaultAsync(a => a.Id == accountId && a.AccountStatus == CustomerAccountStatus.ServiceHold, ct);
        if (account is null) return (false, "Service Hold account not found.");
        account.AccountStatus = CustomerAccountStatus.Active;
        var suspendedJobs = await db.ServiceAppointments.Include(a => a.ServiceContract)
            .Where(a => a.ServiceContract.CustomerAccountId == accountId && a.Status == AppointmentStatus.SuspendedServiceHold)
            .ToListAsync(ct);
        foreach (var job in suspendedJobs) job.Status = AppointmentStatus.Scheduled;
        db.AuditLogs.Add(new AuditLog { ActorEmployeeId = employeeId, ActorIdentifier = admin.EmailAddress,
            ActorRole = admin.Role.ToString(), ActionPerformed = "ServiceHoldCleared", TargetEntity = nameof(CustomerAccount),
            TargetEntityId = accountId.ToString(), AuthorizationOutcome = AuditAuthorizationOutcome.Succeeded,
            Details = $"Service Hold cleared; {suspendedJobs.Count} suspended appointments returned to Scheduled." });
        await db.SaveChangesAsync(ct);
        return (true, $"Service Hold cleared. {suspendedJobs.Count} appointment(s) returned to Scheduled.");
    }

    public async Task<IReadOnlyList<CrewReportView>> GetReportsForOfficeAsync(int employeeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await IsActiveOfficeAdminAsync(db, employeeId, ct)) return [];
        return await db.CrewReports.AsNoTracking().Where(r => r.Category != CrewReportCategory.ScheduleEditSuggestion).OrderByDescending(r => r.SubmittedAt)
            .Select(r => new CrewReportView(r.Id, r.SubmittedByEmployee.FullName, r.Category, r.Details,
                r.SubmittedAt, r.ServiceAppointment == null ? null : r.ServiceAppointment.Property.StreetAddress,
                r.SubjectEmployee == null ? null : r.SubjectEmployee.FullName, r.ReviewStatus,
                r.ReviewNotes, r.ReviewedAt)).ToListAsync(ct);
    }

    public async Task<(bool Success, string Message)> ReviewCrewReportAsync(
        int employeeId, int reportId, ReportReviewStatus newStatus, string? notes = null, CancellationToken ct = default)
    {
        if (newStatus is not (ReportReviewStatus.UnderReview or ReportReviewStatus.Resolved))
            return (false, "Unsupported operational report status.");
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var admin = await db.EmployeeAccounts.FirstOrDefaultAsync(e => e.Id == employeeId && e.IsActive && e.Role == EmployeeRole.OfficeAdministrator, ct);
        if (admin is null) return (false, "Only Office Administration can review crew reports.");
        var report = await db.CrewReports.FirstOrDefaultAsync(r => r.Id == reportId && r.Category != CrewReportCategory.ScheduleEditSuggestion, ct);
        if (report is null) return (false, "Crew report not found.");
        var trimmedNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (trimmedNotes is { Length: > 1000 })
            return (false, "Review notes must be 1,000 characters or fewer.");
        report.ReviewStatus = newStatus;
        report.ReviewedByEmployeeId = admin.Id;
        report.ReviewedAt = timeProvider.GetUtcNow();
        if (trimmedNotes is not null) report.ReviewNotes = trimmedNotes;
        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = timeProvider.GetUtcNow(),
            ActorEmployeeId = employeeId,
            ActorIdentifier = admin.EmailAddress,
            ActorRole = admin.Role.ToString(),
            ActionPerformed = $"CrewReport.{newStatus}",
            TargetEntity = nameof(CrewReport),
            TargetEntityId = report.Id.ToString(),
            AuthorizationOutcome = AuditAuthorizationOutcome.Succeeded,
            Details = trimmedNotes ?? $"Marked operational report #{report.Id} as {newStatus}."
        });
        await db.SaveChangesAsync(ct);
        return (true, $"Operational report marked {newStatus}.");
    }

    public async Task<IReadOnlyList<CompletedJobNoticeView>> GetCompletedJobsForOfficeAsync(int employeeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await IsActiveOfficeAdminAsync(db, employeeId, ct)) return [];
        var jobs = await db.ServiceAppointments.AsNoTracking().Where(a => a.Status == AppointmentStatus.Completed)
            .OrderByDescending(a => a.CompletedAt)
            .Select(a => new
            {
                a.Id,
                Address = a.Property.StreetAddress,
                CustomerName = a.ServiceContract.CustomerAccount.FullName,
                CustomerEmail = a.ServiceContract.CustomerAccount.EmailAddress,
                a.CompletedAt,
                a.CrewNotes
            })
            .ToListAsync(ct);

        var noticeLogs = await db.NotificationLogs.AsNoTracking()
            .Where(n => n.RecipientKind == NotificationRecipientKind.Customer && n.Subject == "Your service has been completed")
            .OrderByDescending(n => n.CreatedAt)
            .Select(n => new { n.RecipientEmail, n.Body, n.Status, n.FailureReason })
            .ToListAsync(ct);

        return jobs.Select(j =>
        {
            var match = noticeLogs.FirstOrDefault(n =>
                            string.Equals(n.RecipientEmail, j.CustomerEmail, StringComparison.OrdinalIgnoreCase)
                            && n.Body.Contains(j.Address, StringComparison.OrdinalIgnoreCase))
                        ?? noticeLogs.FirstOrDefault(n =>
                            string.Equals(n.RecipientEmail, j.CustomerEmail, StringComparison.OrdinalIgnoreCase));
            return new CompletedJobNoticeView(
                j.Id, j.Address, j.CustomerName, j.CustomerEmail, j.CompletedAt, j.CrewNotes,
                match?.Status, match?.FailureReason);
        }).ToList();
    }

    public async Task<(bool Success, string Message)> RetryCompletionNotificationAsync(int employeeId, int appointmentId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await db.EmployeeAccounts.FirstOrDefaultAsync(e => e.Id == employeeId && e.IsActive && e.Role == EmployeeRole.OfficeAdministrator, ct);
        if (employee is null) return (false, "Only Office Administration can retry customer notifications.");
        var job = await db.ServiceAppointments.Include(a => a.Property).Include(a => a.ServiceContract).ThenInclude(c => c.CustomerAccount)
            .FirstOrDefaultAsync(a => a.Id == appointmentId && a.Status == AppointmentStatus.Completed, ct);
        if (job is null) return (false, "Completed job not found.");
        NotificationBatchResult batch;
        try
        {
            batch = await notifications.SendAsync([CompletionNotice(job, job.Property.StreetAddress)], ct);
        }
        catch
        {
            batch = new NotificationBatchResult(0, 1);
        }
        db.AuditLogs.Add(new AuditLog { ActorEmployeeId = employeeId, ActorIdentifier = employee.EmailAddress,
            ActorRole = employee.Role.ToString(),
            ActionPerformed = batch.Failed == 0 ? "CustomerCompletionNotificationRetrySent" : "CustomerCompletionNotificationRetryFailed",
            TargetEntity = nameof(ServiceAppointment), TargetEntityId = appointmentId.ToString(),
            AuthorizationOutcome = AuditAuthorizationOutcome.SystemEvent,
            Details = $"Retry for {job.ServiceContract.CustomerAccount.EmailAddress}: {(batch.Failed == 0 ? "recorded" : "failed")}." });
        await db.SaveChangesAsync(ct);
        return batch.Failed == 0
            ? (true, "Completion notice re-sent.")
            : (false, "Retry failed: the customer's email address is missing or invalid.");
    }

    private static Task<bool> IsActiveOfficeAdminAsync(GrassIsGreenerDbContext db, int employeeId, CancellationToken ct) =>
        db.EmployeeAccounts.AnyAsync(e => e.Id == employeeId && e.IsActive && e.Role == EmployeeRole.OfficeAdministrator, ct);

    private async Task NotifyOfficeAdminsAsync(
        GrassIsGreenerDbContext db, string subject, string body, CancellationToken ct)
    {
        var admins = await db.EmployeeAccounts.AsNoTracking()
            .Where(e => e.IsActive && e.Role == EmployeeRole.OfficeAdministrator)
            .Select(e => new { e.FullName, e.EmailAddress })
            .ToListAsync(ct);
        if (admins.Count == 0) return;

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
            // Keep the primary operational mutation persisted even if the notification outbox fails.
        }
    }
}
