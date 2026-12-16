using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>Crew-side form: a schedule concern or proposed appointment change (FR-04.5, FR-05.5, BR-14).</summary>
public sealed class ScheduleConcernInput
{
    public int? ServiceAppointmentId { get; set; }
    public string Details { get; set; } = string.Empty;
    public DateOnly? ProposedDate { get; set; }
}

/// <summary>Office Administrator's note on a decision.</summary>
public sealed class ConcernDecisionInput
{
    public string? Notes { get; set; }
}

public sealed record CrewAppointmentOption(int Id, string Label);

public sealed record MyConcernItem(
    int Id,
    DateTimeOffset SubmittedAt,
    string Details,
    DateOnly? ProposedDate,
    string? AppointmentSummary,
    ReportReviewStatus Status,
    string? ReviewNotes,
    DateTimeOffset? ReviewedAt,
    string? ReviewedBy);

public enum ConcernQueueFilter
{
    Open = 0,
    Approved = 1,
    Declined = 2
}

public sealed record ConcernQueueItem(
    int Id,
    DateTimeOffset SubmittedAt,
    string SubmitterName,
    EmployeeRole SubmitterRole,
    string? CrewName,
    string Details,
    DateOnly? ProposedDate,
    int? AppointmentId,
    DateOnly? AppointmentDate,
    string? AppointmentSummary,
    ReportReviewStatus Status,
    string? ReviewNotes,
    DateTimeOffset? ReviewedAt,
    string? ReviewedBy)
{
    public bool IsOpen => Status is ReportReviewStatus.Pending or ReportReviewStatus.UnderReview;
}

public sealed record ConcernQueueView(
    IReadOnlyList<ConcernQueueItem> Items, int OpenCount, int ApprovedCount, int DeclinedCount);

/// <summary>
/// Schedule concerns and proposed appointment changes (US-09; FR-03.5, FR-04.5, FR-05.5; BR-14).
///
/// Crew Members and Crew Leaders can only <em>submit</em> concerns here. They have no way to change an
/// appointment: that lives in <see cref="MasterScheduleService"/>, which only Office Administrators can use.
/// Approving a concern records the decision and tells the submitter; the administrator then makes any schedule
/// change on the Master Schedule themselves.
/// </summary>
public class ScheduleConcernService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider,
    INotificationService notifications)
{
    private static readonly EmployeeRole[] CrewRoles = [EmployeeRole.CrewMember, EmployeeRole.CrewLeader];
    private static readonly EmployeeRole[] OfficeAdminOnly = [EmployeeRole.OfficeAdministrator];

    private DateOnly TodayCentral() =>
        DateOnly.FromDateTime(BusinessTime.ToCentral(timeProvider.GetUtcNow()).DateTime);

    // ----------------------------------------------------------------------------------------------
    // Crew side (AC 1, 7)
    // ----------------------------------------------------------------------------------------------

    /// <summary>The submitter's crew's upcoming appointments, so a concern can reference a specific job.</summary>
    public async Task<StaffOperationResult<IReadOnlyList<CrewAppointmentOption>>> GetMyAppointmentOptionsAsync(
        int employeeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await StaffAccess.RequireRoleAsync(db, timeProvider, employeeId, CrewRoles,
            "ScheduleConcern.ViewOptions", nameof(CrewReport), null, ct);
        if (employee is null)
            return StaffOperationResult<IReadOnlyList<CrewAppointmentOption>>.FromFailure(StaffOperationResult.Forbidden());

        var crewId = await ResolveCrewIdAsync(db, employee, ct);
        if (crewId is null)
            return StaffOperationResult<IReadOnlyList<CrewAppointmentOption>>.WithData([]);

        var today = TodayCentral();
        var query = db.ServiceAppointments
            .AsNoTracking()
            .Where(a => a.AssignedCrewId == crewId
                        && a.ScheduledDate >= today
                        && a.Status != AppointmentStatus.Cancelled
                        && a.Status != AppointmentStatus.Completed);

        if (employee.Role == EmployeeRole.CrewMember)
            query = query.Where(a => a.AssignedCrewMemberId == employee.Id);

        var rows = await query
            .OrderBy(a => a.ScheduledDate).ThenBy(a => a.WindowStart)
            .Select(a => new
            {
                a.Id,
                a.ScheduledDate,
                a.WindowStart,
                a.WindowEnd,
                Service = a.ServiceContract.ServiceCategory,
                Address = a.Property.StreetAddress
            })
            .ToListAsync(ct);

        IReadOnlyList<CrewAppointmentOption> options = rows
            .Select(r => new CrewAppointmentOption(r.Id,
                $"{r.ScheduledDate:ddd, MMM d} {r.WindowStart:h:mm tt}-{r.WindowEnd:h:mm tt} - " +
                $"{QuoteDisplay.ServiceLabel(r.Service)} - {r.Address}"))
            .ToList();
        return StaffOperationResult<IReadOnlyList<CrewAppointmentOption>>.WithData(options);
    }

    public async Task<StaffOperationResult> SubmitConcernAsync(
        int employeeId, ScheduleConcernInput input, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await StaffAccess.RequireRoleAsync(db, timeProvider, employeeId, CrewRoles,
            "ScheduleConcern.Submit", nameof(CrewReport), null, ct);
        if (employee is null)
            return StaffOperationResult.Forbidden("Only Crew Members and Crew Leaders can submit schedule concerns.");

        var errors = new Dictionary<string, string>();
        var details = input.Details?.Trim() ?? string.Empty;
        if (details.Length == 0)
            errors[nameof(ScheduleConcernInput.Details)] = "Please describe the concern or the change you suggest.";
        else if (details.Length > 2000)
            errors[nameof(ScheduleConcernInput.Details)] = "Details must be 2000 characters or fewer.";

        if (input.ProposedDate is { } proposed)
        {
            if (proposed < TodayCentral())
                errors[nameof(ScheduleConcernInput.ProposedDate)] = "The proposed date cannot be in the past.";
            else if (proposed.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                errors[nameof(ScheduleConcernInput.ProposedDate)] = "Please choose a weekday.";
        }

        if (input.ServiceAppointmentId is { } appointmentId)
        {
            // Crew can only reference jobs on their own schedule / crew schedule (account-scoped access, DC-01).
            var crewId = await ResolveCrewIdAsync(db, employee, ct);
            var onMyScope = crewId is not null && await db.ServiceAppointments
                .AnyAsync(a => a.Id == appointmentId
                               && a.AssignedCrewId == crewId
                               && (employee.Role != EmployeeRole.CrewMember || a.AssignedCrewMemberId == employee.Id), ct);
            if (!onMyScope)
                errors[nameof(ScheduleConcernInput.ServiceAppointmentId)] = employee.Role == EmployeeRole.CrewMember
                    ? "Choose one of your assigned appointments."
                    : "Choose one of your crew's appointments.";
        }

        if (errors.Count > 0)
            return StaffOperationResult.Invalid(errors);

        var report = new CrewReport
        {
            SubmittedByEmployeeId = employee.Id,
            ServiceAppointmentId = input.ServiceAppointmentId,
            Category = CrewReportCategory.ScheduleEditSuggestion,
            Details = details,
            ProposedScheduledDate = input.ProposedDate,
            SubmittedAt = timeProvider.GetUtcNow(),
            ReviewStatus = ReportReviewStatus.Pending
        };
        db.CrewReports.Add(report);
        await db.SaveChangesAsync(ct);

        StaffAccess.Audit(db, timeProvider, employee, "ScheduleConcern.Submitted",
            nameof(CrewReport), report.Id.ToString(),
            $"Appointment id {input.ServiceAppointmentId?.ToString() ?? "none"}; proposed date {input.ProposedDate?.ToString("yyyy-MM-dd") ?? "none"}");
        await db.SaveChangesAsync(ct);

        return StaffOperationResult.Ok(
            "Your concern was sent to Office Administration. You will be notified of the decision.", report.Id);
    }

    public async Task<StaffOperationResult<IReadOnlyList<MyConcernItem>>> GetMySubmissionsAsync(
        int employeeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await StaffAccess.RequireRoleAsync(db, timeProvider, employeeId, CrewRoles,
            "ScheduleConcern.ViewMine", nameof(CrewReport), null, ct);
        if (employee is null)
            return StaffOperationResult<IReadOnlyList<MyConcernItem>>.FromFailure(StaffOperationResult.Forbidden());

        var rows = await db.CrewReports
            .AsNoTracking()
            .Where(r => r.SubmittedByEmployeeId == employee.Id
                        && r.Category == CrewReportCategory.ScheduleEditSuggestion)
            .OrderByDescending(r => r.SubmittedAt)
            .Take(25)
            .Select(r => new
            {
                r.Id,
                r.SubmittedAt,
                r.Details,
                r.ProposedScheduledDate,
                Appointment = r.ServiceAppointment == null ? null : new
                {
                    r.ServiceAppointment.ScheduledDate,
                    r.ServiceAppointment.WindowStart,
                    Address = r.ServiceAppointment.Property.StreetAddress
                },
                r.ReviewStatus,
                r.ReviewNotes,
                r.ReviewedAt,
                ReviewedBy = r.ReviewedByEmployee == null ? null : r.ReviewedByEmployee.FullName
            })
            .ToListAsync(ct);

        IReadOnlyList<MyConcernItem> items = rows
            .Select(r => new MyConcernItem(
                r.Id, r.SubmittedAt, r.Details, r.ProposedScheduledDate,
                r.Appointment is null
                    ? null
                    : $"{r.Appointment.ScheduledDate:ddd, MMM d} {r.Appointment.WindowStart:h:mm tt} - {r.Appointment.Address}",
                r.ReviewStatus, r.ReviewNotes, r.ReviewedAt, r.ReviewedBy))
            .ToList();
        return StaffOperationResult<IReadOnlyList<MyConcernItem>>.WithData(items);
    }

    // ----------------------------------------------------------------------------------------------
    // Office Administrator side (AC 2, 3, 4, 5, 6)
    // ----------------------------------------------------------------------------------------------

    public async Task<StaffOperationResult<ConcernQueueView>> GetQueueAsync(
        int employeeId, ConcernQueueFilter filter, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var admin = await StaffAccess.RequireRoleAsync(db, timeProvider, employeeId, OfficeAdminOnly,
            "ScheduleConcern.ViewQueue", nameof(CrewReport), null, ct);
        if (admin is null)
            return StaffOperationResult<ConcernQueueView>.FromFailure(StaffOperationResult.Forbidden());

        var concerns = db.CrewReports.AsNoTracking()
            .Where(r => r.Category == CrewReportCategory.ScheduleEditSuggestion);

        var openCount = await concerns.CountAsync(
            r => r.ReviewStatus == ReportReviewStatus.Pending || r.ReviewStatus == ReportReviewStatus.UnderReview, ct);
        var approvedCount = await concerns.CountAsync(r => r.ReviewStatus == ReportReviewStatus.Approved, ct);
        var declinedCount = await concerns.CountAsync(r => r.ReviewStatus == ReportReviewStatus.Declined, ct);

        var filtered = filter switch
        {
            ConcernQueueFilter.Approved => concerns.Where(r => r.ReviewStatus == ReportReviewStatus.Approved),
            ConcernQueueFilter.Declined => concerns.Where(r => r.ReviewStatus == ReportReviewStatus.Declined),
            _ => concerns.Where(r => r.ReviewStatus == ReportReviewStatus.Pending
                                     || r.ReviewStatus == ReportReviewStatus.UnderReview)
        };

        var rows = await filtered
            .Select(r => new
            {
                r.Id,
                r.SubmittedAt,
                SubmitterName = r.SubmittedByEmployee.FullName,
                SubmitterRole = r.SubmittedByEmployee.Role,
                CrewName = r.SubmittedByEmployee.AssignedCrew != null
                    ? r.SubmittedByEmployee.AssignedCrew.Name
                    : (r.SubmittedByEmployee.SupervisedCrew != null ? r.SubmittedByEmployee.SupervisedCrew.Name : null),
                r.Details,
                r.ProposedScheduledDate,
                r.ServiceAppointmentId,
                Appointment = r.ServiceAppointment == null ? null : new
                {
                    r.ServiceAppointment.ScheduledDate,
                    r.ServiceAppointment.WindowStart,
                    r.ServiceAppointment.WindowEnd,
                    Service = r.ServiceAppointment.ServiceContract.ServiceCategory,
                    Address = r.ServiceAppointment.Property.StreetAddress
                },
                r.ReviewStatus,
                r.ReviewNotes,
                r.ReviewedAt,
                ReviewedBy = r.ReviewedByEmployee == null ? null : r.ReviewedByEmployee.FullName
            })
            .ToListAsync(ct);

        var items = rows
            .Select(r => new ConcernQueueItem(
                r.Id, r.SubmittedAt, r.SubmitterName, r.SubmitterRole, r.CrewName, r.Details,
                r.ProposedScheduledDate, r.ServiceAppointmentId,
                r.Appointment?.ScheduledDate,
                r.Appointment is null
                    ? null
                    : $"{r.Appointment.ScheduledDate:ddd, MMM d} {r.Appointment.WindowStart:h:mm tt}-{r.Appointment.WindowEnd:h:mm tt} - " +
                      $"{QuoteDisplay.ServiceLabel(r.Appointment.Service)} - {r.Appointment.Address}",
                r.ReviewStatus, r.ReviewNotes, r.ReviewedAt, r.ReviewedBy))
            .OrderBy(i => i.IsOpen ? 0 : 1)
            .ThenBy(i => i.IsOpen ? i.SubmittedAt : DateTimeOffset.MaxValue)
            .ThenByDescending(i => i.ReviewedAt ?? i.SubmittedAt)
            .ToList();

        return StaffOperationResult<ConcernQueueView>.WithData(
            new ConcernQueueView(items, openCount, approvedCount, declinedCount));
    }

    public Task<StaffOperationResult> ApproveAsync(
        int employeeId, int reportId, ConcernDecisionInput input, CancellationToken ct = default) =>
        DecideAsync(employeeId, reportId, input, approve: true, ct);

    public Task<StaffOperationResult> DeclineAsync(
        int employeeId, int reportId, ConcernDecisionInput input, CancellationToken ct = default) =>
        DecideAsync(employeeId, reportId, input, approve: false, ct);

    private async Task<StaffOperationResult> DecideAsync(
        int employeeId, int reportId, ConcernDecisionInput input, bool approve, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var action = approve ? "ScheduleConcern.Approve" : "ScheduleConcern.Decline";
        var admin = await StaffAccess.RequireRoleAsync(db, timeProvider, employeeId, OfficeAdminOnly,
            action, nameof(CrewReport), reportId.ToString(), ct);
        if (admin is null)
            return StaffOperationResult.Forbidden("Only Office Administrators can decide on schedule concerns.");

        var notes = input.Notes?.Trim();
        var errors = new Dictionary<string, string>();
        if (notes is { Length: > 1000 })
            errors[nameof(ConcernDecisionInput.Notes)] = "Notes must be 1000 characters or fewer.";
        if (!approve && string.IsNullOrWhiteSpace(notes))
            errors[nameof(ConcernDecisionInput.Notes)] = "Please explain why this suggestion is being declined.";
        if (errors.Count > 0)
            return StaffOperationResult.Invalid(errors);

        var report = await db.CrewReports
            .Include(r => r.SubmittedByEmployee).ThenInclude(e => e.AssignedCrew)
            .FirstOrDefaultAsync(r => r.Id == reportId && r.Category == CrewReportCategory.ScheduleEditSuggestion, ct);
        if (report is null)
            return StaffOperationResult.NotFound("That schedule concern could not be found.");

        if (report.ReviewStatus is not (ReportReviewStatus.Pending or ReportReviewStatus.UnderReview))
            return StaffOperationResult.RuleViolation("A decision has already been recorded for this concern.");

        var now = timeProvider.GetUtcNow();
        report.ReviewStatus = approve ? ReportReviewStatus.Approved : ReportReviewStatus.Declined;
        report.ReviewedByEmployeeId = admin.Id;
        report.ReviewedAt = now;
        report.ReviewNotes = string.IsNullOrWhiteSpace(notes) ? null : notes;

        StaffAccess.Audit(db, timeProvider, admin,
            approve ? "ScheduleConcern.Approved" : "ScheduleConcern.Declined",
            nameof(CrewReport), report.Id.ToString(), $"Submitted by {report.SubmittedByEmployee.FullName}");

        // Tell the submitter and, for crew members, their crew leader (AC 6).
        var recipients = new List<EmployeeAccount> { report.SubmittedByEmployee };
        if (report.SubmittedByEmployee.AssignedCrewId is { } crewId)
        {
            var leader = await db.Crews
                .Where(c => c.Id == crewId && c.CrewLeaderId != null)
                .Select(c => c.CrewLeader)
                .FirstOrDefaultAsync(ct);
            if (leader is { IsActive: true } && leader.Id != report.SubmittedByEmployeeId)
                recipients.Add(leader);
        }

        await db.SaveChangesAsync(ct);

        var verdict = approve ? "approved" : "declined";
        var excerpt = report.Details.Length <= 200 ? report.Details : report.Details[..200] + "...";
        var messages = recipients.Select(r => new NotificationMessage(
            NotificationRecipientKind.Employee, r.FullName, r.EmailAddress,
            $"Schedule concern {verdict}",
            $"Hello {r.FullName},\n\n{admin.FullName} {verdict} the schedule concern from " +
            $"{report.SubmittedByEmployee.FullName} (submitted {BusinessTime.FormatDateTime(report.SubmittedAt)} CT):\n\"{excerpt}\"\n\n" +
            (report.ReviewNotes is null ? "" : $"Notes from the office: {report.ReviewNotes}\n\n") +
            (approve
                ? "The office will update the Master Schedule if a change is needed.\n\n"
                : "No change was made to the Master Schedule.\n\n") +
            "The Grass is Greener")).ToList();

        var delivered = "";
        try
        {
            var outcome = await notifications.SendAsync(messages, ct);
            delivered = outcome.Failed == 0
                ? $" {outcome.Sent} employee(s) notified."
                : $" {outcome.Failed} notification(s) could not be delivered.";
        }
        catch (Exception)
        {
            delivered = " The decision was saved, but notifying the employee(s) failed.";
        }

        return StaffOperationResult.Ok($"Concern {verdict}." + delivered, report.Id);
    }

    // ----------------------------------------------------------------------------------------------

    private static async Task<int?> ResolveCrewIdAsync(
        GrassIsGreenerDbContext db, EmployeeAccount employee, CancellationToken ct)
    {
        if (employee.Role == EmployeeRole.CrewLeader)
        {
            return await db.Crews
                .Where(c => c.CrewLeaderId == employee.Id)
                .Select(c => (int?)c.Id)
                .FirstOrDefaultAsync(ct);
        }
        return employee.AssignedCrewId;
    }
}
