using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>Form model for creating or editing an appointment on the Master Schedule.</summary>
public sealed class AppointmentInput
{
    public int? ServiceContractId { get; set; }
    public DateOnly? Date { get; set; }
    public TimeOnly? WindowStart { get; set; }
    public TimeOnly? WindowEnd { get; set; }
    public int? CrewId { get; set; }
    public int? CrewMemberId { get; set; }
}

/// <summary>Form model for moving a weather-delayed appointment to the Friday buffer day (FR-03.3).</summary>
public sealed class WeatherMoveInput
{
    public TimeOnly? WindowStart { get; set; }
    public TimeOnly? WindowEnd { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed record ScheduleItem(
    int Id,
    DateOnly Date,
    TimeOnly WindowStart,
    TimeOnly WindowEnd,
    ServiceCategory Service,
    string CustomerName,
    string Address,
    string ZipCode,
    int? CrewId,
    string? CrewName,
    int? CrewMemberId,
    string? CrewMemberName,
    AppointmentStatus Status,
    bool WeatherBufferFlag,
    string? WeatherDelayReason,
    int ServiceContractId,
    bool AccountOnHold)
{
    /// <summary>Only appointments that have not started, finished or been cancelled can be changed.</summary>
    public bool IsEditable => Status is AppointmentStatus.Scheduled
        or AppointmentStatus.Delayed
        or AppointmentStatus.RescheduledFridayBuffer;

    public bool CanMoveToFriday => IsEditable && !WeatherBufferFlag
        && Date.DayOfWeek is >= DayOfWeek.Monday and <= DayOfWeek.Thursday;
}

public sealed record ScheduleWeekView(DateOnly WeekStart, IReadOnlyList<ScheduleItem> Items);

public sealed record ContractOption(int Id, string Label);

public sealed record CrewOption(int Id, string Name, string Zone, IReadOnlyList<CrewMemberOption> Members);

public sealed record ScheduleFormOptions(IReadOnlyList<ContractOption> Contracts, IReadOnlyList<CrewOption> Crews);

/// <summary>
/// Master Schedule management for Office Administrators (US-08; FR-03.1 to FR-03.3; BR-04, BR-15).
///
/// This is the only place appointments are created, edited, moved or deleted by staff. Every operation
/// re-verifies on the server that the actor is an active Office Administrator, so Crew Members and Crew Leaders
/// can never change confirmed appointments (BR-14, BR-15), and every change is audited (DC-04, FR-08.3).
/// </summary>
public class MasterScheduleService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider,
    INotificationService notifications)
{
    private static readonly EmployeeRole[] OfficeAdminOnly = [EmployeeRole.OfficeAdministrator];

    // ----------------------------------------------------------------------------------------------
    // Reads
    // ----------------------------------------------------------------------------------------------

    public static DateOnly MondayOf(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    public DateOnly TodayCentral() =>
        DateOnly.FromDateTime(BusinessTime.ToCentral(timeProvider.GetUtcNow()).DateTime);

    public async Task<StaffOperationResult<ScheduleWeekView>> GetWeekAsync(
        int employeeId, DateOnly anyDateInWeek, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await RequireOfficeAdminAsync(db, employeeId, "MasterSchedule.View", null, ct) is null)
            return StaffOperationResult<ScheduleWeekView>.FromFailure(StaffOperationResult.Forbidden());

        var weekStart = MondayOf(anyDateInWeek);
        var weekEnd = weekStart.AddDays(4);

        var items = await db.ServiceAppointments
            .AsNoTracking()
            .Where(a => a.ScheduledDate >= weekStart && a.ScheduledDate <= weekEnd
                        && a.Status != AppointmentStatus.Cancelled)
            .Select(a => new ScheduleItem(
                a.Id,
                a.ScheduledDate,
                a.WindowStart,
                a.WindowEnd,
                a.ServiceContract.ServiceCategory,
                a.ServiceContract.CustomerAccount.FullName,
                a.Property.StreetAddress,
                a.Property.ZipCode,
                a.AssignedCrewId,
                a.AssignedCrew != null ? a.AssignedCrew.Name : null,
                a.AssignedCrewMemberId,
                a.AssignedCrewMember != null ? a.AssignedCrewMember.FullName : null,
                a.Status,
                a.WeatherBufferFlag,
                a.WeatherDelayReason,
                a.ServiceContractId,
                a.ServiceContract.CustomerAccount.AccountStatus == CustomerAccountStatus.ServiceHold))
            .ToListAsync(ct);

        var ordered = items.OrderBy(i => i.Date).ThenBy(i => i.WindowStart).ToList();
        return StaffOperationResult<ScheduleWeekView>.WithData(new ScheduleWeekView(weekStart, ordered));
    }

    public async Task<StaffOperationResult<ScheduleFormOptions>> GetFormOptionsAsync(
        int employeeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await RequireOfficeAdminAsync(db, employeeId, "MasterSchedule.ViewOptions", null, ct) is null)
            return StaffOperationResult<ScheduleFormOptions>.FromFailure(StaffOperationResult.Forbidden());

        // Only active contracts for accounts in good standing can receive new appointments (IR-09).
        var contractRows = await db.ServiceContracts
            .AsNoTracking()
            .Where(c => c.ContractStatus == ServiceContractStatus.Active
                        && c.CustomerAccount.AccountStatus != CustomerAccountStatus.ServiceHold)
            .OrderBy(c => c.CustomerAccount.FullName)
            .Select(c => new
            {
                c.Id,
                Customer = c.CustomerAccount.FullName,
                c.ServiceCategory,
                Address = c.Property.StreetAddress
            })
            .ToListAsync(ct);

        var contracts = contractRows
            .Select(c => new ContractOption(
                c.Id, $"{c.Customer} - {QuoteDisplay.ServiceLabel(c.ServiceCategory)} - {c.Address}"))
            .ToList();

        var crewRows = await db.Crews
            .AsNoTracking()
            .Include(c => c.Members)
            .OrderBy(c => c.Name)
            .ToListAsync(ct);

        var crews = crewRows
            .Select(c => new CrewOption(
                c.Id,
                c.Name,
                c.LocationZone,
                c.Members.Where(m => m.IsActive).OrderBy(m => m.FullName)
                    .Select(m => new CrewMemberOption(m.Id, m.FullName)).ToList()))
            .ToList();

        return StaffOperationResult<ScheduleFormOptions>.WithData(new ScheduleFormOptions(contracts, crews));
    }

    // ----------------------------------------------------------------------------------------------
    // Create (AC 1, 2, 3, 6, 7)
    // ----------------------------------------------------------------------------------------------

    public async Task<StaffOperationResult> CreateAppointmentAsync(
        int employeeId, AppointmentInput input, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await RequireOfficeAdminAsync(db, employeeId, "MasterSchedule.CreateAppointment", null, ct);
        if (employee is null)
            return StaffOperationResult.Forbidden("Only Office Administrators can edit the Master Schedule.");

        if (input.ServiceContractId is null)
        {
            return StaffOperationResult.Invalid(new Dictionary<string, string>
            {
                [nameof(AppointmentInput.ServiceContractId)] = "Choose the service contract this appointment is for."
            });
        }

        var contractId = input.ServiceContractId.Value;
        var contract = await db.ServiceContracts
            .Include(c => c.CustomerAccount)
            .FirstOrDefaultAsync(c => c.Id == contractId, ct);
        if (contract is null)
            return StaffOperationResult.NotFound("That service contract could not be found.");

        // IR-09: nothing is scheduled for an account on Service Hold, and only active contracts get appointments.
        if (contract.CustomerAccount.AccountStatus == CustomerAccountStatus.ServiceHold)
            return StaffOperationResult.RuleViolation(
                "This customer's account is on Service Hold for an overdue balance, so new appointments cannot be scheduled (BR-07).");
        if (contract.ContractStatus != ServiceContractStatus.Active)
            return StaffOperationResult.RuleViolation("Appointments can only be scheduled for active service contracts.");

        var config = await GetConfigAsync(db, ct);
        var errors = await ValidateAsync(db, config, input.Date, input.WindowStart, input.WindowEnd,
            input.CrewId, input.CrewMemberId, excludeAppointmentId: 0, allowFriday: false, ct);
        AddContractTermErrors(errors, contract, input.Date);
        if (errors.Count > 0)
            return StaffOperationResult.Invalid(errors, SummarizeViolation(errors));

        var appointment = new ServiceAppointment
        {
            ServiceContractId = contract.Id,
            PropertyId = contract.PropertyId,
            AssignedCrewId = input.CrewId,
            AssignedCrewMemberId = input.CrewMemberId,
            ScheduledDate = input.Date!.Value,
            WindowStart = input.WindowStart!.Value,
            WindowEnd = input.WindowEnd!.Value,
            Status = AppointmentStatus.Scheduled
        };
        db.ServiceAppointments.Add(appointment);

        // Saved first so the audit entry can carry the new appointment's id.
        await db.SaveChangesAsync(ct);
        StaffAccess.Audit(db, timeProvider, employee, "MasterSchedule.AppointmentCreated",
            nameof(ServiceAppointment), appointment.Id.ToString(),
            $"{contract.ServiceCategory} for {contract.CustomerAccount.FullName} on {appointment.ScheduledDate:yyyy-MM-dd} " +
            $"{appointment.WindowStart:HH:mm}-{appointment.WindowEnd:HH:mm}; crew id {appointment.AssignedCrewId?.ToString() ?? "unassigned"}");
        await db.SaveChangesAsync(ct);

        return StaffOperationResult.Ok(
            $"Appointment scheduled for {appointment.ScheduledDate:dddd, MMM d}.", appointment.Id);
    }

    // ----------------------------------------------------------------------------------------------
    // Update / reschedule (AC 1, 2, 3, 6, 7)
    // ----------------------------------------------------------------------------------------------

    public async Task<StaffOperationResult> UpdateAppointmentAsync(
        int employeeId, int appointmentId, AppointmentInput input, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await RequireOfficeAdminAsync(
            db, employeeId, "MasterSchedule.UpdateAppointment", appointmentId, ct);
        if (employee is null)
            return StaffOperationResult.Forbidden("Only Office Administrators can edit the Master Schedule.");

        var appointment = await LoadForChangeAsync(db, appointmentId, ct);
        if (appointment is null)
            return StaffOperationResult.NotFound("That appointment could not be found.");
        if (!IsEditable(appointment.Status))
            return StaffOperationResult.RuleViolation(
                $"This appointment is {appointment.Status} and can no longer be changed.");
        if (appointment.ServiceContract.CustomerAccount.AccountStatus == CustomerAccountStatus.ServiceHold)
            return StaffOperationResult.RuleViolation(
                "This customer's account is on Service Hold for an overdue balance, so appointments cannot be scheduled or moved (BR-07).");
        if (appointment.ServiceContract.ContractStatus != ServiceContractStatus.Active)
            return StaffOperationResult.RuleViolation(
                "Appointments can only be updated on active service contracts.");

        var config = await GetConfigAsync(db, ct);

        // A Friday appointment is only legitimate if it was already moved there for weather (BR-04).
        var errors = await ValidateAsync(db, config, input.Date, input.WindowStart, input.WindowEnd,
            input.CrewId, input.CrewMemberId, appointment.Id, allowFriday: appointment.WeatherBufferFlag, ct);
        AddContractTermErrors(errors, appointment.ServiceContract, input.Date);
        if (errors.Count > 0)
            return StaffOperationResult.Invalid(errors, SummarizeViolation(errors));

        var oldDate = appointment.ScheduledDate;
        var oldStart = appointment.WindowStart;
        var oldEnd = appointment.WindowEnd;

        appointment.ScheduledDate = input.Date!.Value;
        appointment.WindowStart = input.WindowStart!.Value;
        appointment.WindowEnd = input.WindowEnd!.Value;
        appointment.AssignedCrewId = input.CrewId;
        appointment.AssignedCrewMemberId = input.CrewMemberId;

        // Moving a buffer-day appointment back to a routine day clears the weather state.
        if (appointment.WeatherBufferFlag && appointment.ScheduledDate.DayOfWeek != DayOfWeek.Friday)
        {
            appointment.WeatherBufferFlag = false;
            appointment.WeatherDelayReason = null;
            appointment.Status = AppointmentStatus.Scheduled;
        }

        var timeChanged = oldDate != appointment.ScheduledDate
                          || oldStart != appointment.WindowStart
                          || oldEnd != appointment.WindowEnd;

        StaffAccess.Audit(db, timeProvider, employee, "MasterSchedule.AppointmentUpdated",
            nameof(ServiceAppointment), appointment.Id.ToString(),
            $"{oldDate:yyyy-MM-dd} {oldStart:HH:mm}-{oldEnd:HH:mm} -> {appointment.ScheduledDate:yyyy-MM-dd} " +
            $"{appointment.WindowStart:HH:mm}-{appointment.WindowEnd:HH:mm}; crew id {appointment.AssignedCrewId?.ToString() ?? "unassigned"}");
        await db.SaveChangesAsync(ct);

        var notified = "";
        if (timeChanged)
        {
            notified = await NotifyCustomerAsync(appointment,
                "Your service appointment has been rescheduled",
                $"your {QuoteDisplay.ServiceLabel(appointment.ServiceContract.ServiceCategory)} appointment at " +
                $"{appointment.Property.StreetAddress} was moved from {Describe(oldDate, oldStart, oldEnd)} to " +
                $"{Describe(appointment.ScheduledDate, appointment.WindowStart, appointment.WindowEnd)}.", ct);
        }

        return StaffOperationResult.Ok("Appointment updated." + notified, appointment.Id);
    }

    // ----------------------------------------------------------------------------------------------
    // Weather move to Friday buffer (AC 4, 5)
    // ----------------------------------------------------------------------------------------------

    /// <summary>The Friday buffer day for the week of a routine (Mon-Thu) appointment date.</summary>
    public static DateOnly FridayBufferFor(DateOnly routineDate) =>
        routineDate.AddDays((int)DayOfWeek.Friday - (int)routineDate.DayOfWeek);

    public async Task<StaffOperationResult> MoveToFridayBufferAsync(
        int employeeId, int appointmentId, WeatherMoveInput input, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await RequireOfficeAdminAsync(
            db, employeeId, "MasterSchedule.MoveToFridayBuffer", appointmentId, ct);
        if (employee is null)
            return StaffOperationResult.Forbidden("Only Office Administrators can edit the Master Schedule.");

        var appointment = await LoadForChangeAsync(db, appointmentId, ct);
        if (appointment is null)
            return StaffOperationResult.NotFound("That appointment could not be found.");

        if (appointment.WeatherBufferFlag)
            return StaffOperationResult.RuleViolation("This appointment has already been moved to the Friday buffer day.");
        if (appointment.Status is not (AppointmentStatus.Scheduled or AppointmentStatus.Delayed))
            return StaffOperationResult.RuleViolation(
                $"Only scheduled or delayed appointments can be moved. This one is {appointment.Status}.");
        if (appointment.ScheduledDate.DayOfWeek is not (>= DayOfWeek.Monday and <= DayOfWeek.Thursday))
            return StaffOperationResult.RuleViolation("Only Monday-Thursday appointments can be moved to the Friday buffer day.");

        var reason = input.Reason?.Trim() ?? string.Empty;
        var errors = new Dictionary<string, string>();
        if (reason.Length == 0)
            errors[nameof(WeatherMoveInput.Reason)] = "Please record the weather reason for this schedule change.";
        else if (reason.Length > 500)
            errors[nameof(WeatherMoveInput.Reason)] = "The reason must be 500 characters or fewer.";

        var friday = FridayBufferFor(appointment.ScheduledDate);
        if (friday < TodayCentral())
            return StaffOperationResult.RuleViolation(
                $"That week's Friday buffer day ({friday:MMM d}) has already passed. Reschedule to a Monday-Thursday date instead.");

        var config = await GetConfigAsync(db, ct);
        var timeErrors = await ValidateAsync(db, config, friday, input.WindowStart, input.WindowEnd,
            appointment.AssignedCrewId, appointment.AssignedCrewMemberId, appointment.Id, allowFriday: true, ct);
        foreach (var (key, value) in timeErrors)
            errors[key] = value;
        if (errors.Count > 0)
            return StaffOperationResult.Invalid(errors, SummarizeViolation(errors));

        var oldDate = appointment.ScheduledDate;
        var oldStart = appointment.WindowStart;
        var oldEnd = appointment.WindowEnd;

        appointment.ScheduledDate = friday;
        appointment.WindowStart = input.WindowStart!.Value;
        appointment.WindowEnd = input.WindowEnd!.Value;
        appointment.WeatherBufferFlag = true;
        appointment.WeatherDelayReason = reason;
        appointment.Status = AppointmentStatus.RescheduledFridayBuffer;

        StaffAccess.Audit(db, timeProvider, employee, "MasterSchedule.MovedToFridayBuffer",
            nameof(ServiceAppointment), appointment.Id.ToString(),
            $"Weather delay: {reason}. {oldDate:yyyy-MM-dd} {oldStart:HH:mm}-{oldEnd:HH:mm} -> " +
            $"{friday:yyyy-MM-dd} {appointment.WindowStart:HH:mm}-{appointment.WindowEnd:HH:mm}");
        await db.SaveChangesAsync(ct);

        var notified = await NotifyCustomerAsync(appointment,
            "Weather delay: your service has been rescheduled",
            $"because of weather, your {QuoteDisplay.ServiceLabel(appointment.ServiceContract.ServiceCategory)} appointment at " +
            $"{appointment.Property.StreetAddress} was moved from {Describe(oldDate, oldStart, oldEnd)} to " +
            $"{Describe(friday, appointment.WindowStart, appointment.WindowEnd)}. Reason: {reason}", ct);

        return StaffOperationResult.Ok($"Moved to the Friday buffer day ({friday:MMM d}). Reason recorded." + notified, appointment.Id);
    }

    // ----------------------------------------------------------------------------------------------
    // Delete (AC 1)
    // ----------------------------------------------------------------------------------------------

    public async Task<StaffOperationResult> DeleteAppointmentAsync(
        int employeeId, int appointmentId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await RequireOfficeAdminAsync(
            db, employeeId, "MasterSchedule.DeleteAppointment", appointmentId, ct);
        if (employee is null)
            return StaffOperationResult.Forbidden("Only Office Administrators can edit the Master Schedule.");

        var appointment = await LoadForChangeAsync(db, appointmentId, ct);
        if (appointment is null)
            return StaffOperationResult.NotFound("That appointment could not be found.");

        if (!IsEditable(appointment.Status) || appointment.CompletedAt is not null)
            return StaffOperationResult.RuleViolation(
                $"An appointment that is {appointment.Status} cannot be deleted; its record is kept for service history.");

        var hasRelatedRecords =
            await db.CrewReports.AnyAsync(r => r.ServiceAppointmentId == appointmentId, ct)
            || await db.InvoiceLineItems.AnyAsync(l => l.ServiceAppointmentId == appointmentId, ct);
        if (hasRelatedRecords)
            return StaffOperationResult.RuleViolation(
                "This appointment has related reports or invoice items, so it cannot be deleted.");

        var summary = $"{appointment.ServiceContract.ServiceCategory} at {appointment.Property.StreetAddress} on " +
                      $"{appointment.ScheduledDate:yyyy-MM-dd} {appointment.WindowStart:HH:mm}-{appointment.WindowEnd:HH:mm}";

        StaffAccess.Audit(db, timeProvider, employee, "MasterSchedule.AppointmentDeleted",
            nameof(ServiceAppointment), appointment.Id.ToString(), summary);
        db.ServiceAppointments.Remove(appointment);
        await db.SaveChangesAsync(ct);

        return StaffOperationResult.Ok("Appointment deleted.");
    }

    // ----------------------------------------------------------------------------------------------
    // Validation (AC 2, 3, 6, 7)
    // ----------------------------------------------------------------------------------------------

    private async Task<Dictionary<string, string>> ValidateAsync(
        GrassIsGreenerDbContext db,
        SystemConfiguration config,
        DateOnly? date,
        TimeOnly? start,
        TimeOnly? end,
        int? crewId,
        int? crewMemberId,
        int excludeAppointmentId,
        bool allowFriday,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        var businessStart = config.BusinessHoursStart;
        var businessEnd = config.BusinessHoursEnd;

        // Date: Monday-Thursday only; Friday is the weather buffer (BR-04, FR-03.2).
        if (date is null)
        {
            errors[nameof(AppointmentInput.Date)] = "Choose a date.";
        }
        else if (date.Value < TodayCentral())
        {
            errors[nameof(AppointmentInput.Date)] = "Appointments cannot be scheduled in the past.";
        }
        else if (date.Value.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            errors[nameof(AppointmentInput.Date)] =
                "Routine appointments can only be scheduled Monday through Thursday (BR-04).";
        }
        else if (date.Value.DayOfWeek == DayOfWeek.Friday && !allowFriday)
        {
            errors[nameof(AppointmentInput.Date)] =
                "Routine appointments cannot be scheduled on Fridays. Friday is reserved as the weather buffer day (BR-04). " +
                "To use it, move a weather-delayed appointment with \"Move to Friday\".";
        }

        // Window: inside business hours (BR-04, FR-03.2).
        if (start is null)
            errors[nameof(AppointmentInput.WindowStart)] = "Choose a start time.";
        if (end is null)
            errors[nameof(AppointmentInput.WindowEnd)] = "Choose an end time.";
        if (start is { } s && end is { } e)
        {
            if (e <= s)
            {
                errors[nameof(AppointmentInput.WindowEnd)] = "The end time must be after the start time.";
            }
            else
            {
                if (s < businessStart)
                {
                    errors[nameof(AppointmentInput.WindowStart)] =
                        $"Appointments must start within business hours ({businessStart:h:mm tt} to {businessEnd:h:mm tt}) (BR-04).";
                }
                if (e > businessEnd)
                {
                    errors[nameof(AppointmentInput.WindowEnd)] =
                        $"Appointments must end within business hours ({businessStart:h:mm tt} to {businessEnd:h:mm tt}) (BR-04).";
                }
            }
        }

        // Crew: must exist, and the same crew cannot be double-booked (FR-03.2 / US-08 AC6).
        if (crewMemberId is not null && crewId is null)
        {
            errors[nameof(AppointmentInput.CrewMemberId)] = "Choose a crew before choosing a crew member.";
        }

        if (crewId is { } cid)
        {
            var crewExists = await db.Crews.AnyAsync(c => c.Id == cid, ct);
            if (!crewExists)
            {
                errors[nameof(AppointmentInput.CrewId)] = "That crew could not be found.";
            }
            else
            {
                if (crewMemberId is { } mid)
                {
                    var belongs = await db.EmployeeAccounts.AnyAsync(
                        m => m.Id == mid && m.IsActive && m.AssignedCrewId == cid, ct);
                    if (!belongs)
                        errors[nameof(AppointmentInput.CrewMemberId)] = "That crew member is not on the selected crew.";
                }

                if (date is { } d && start is { } cs && end is { } ce && ce > cs)
                {
                    var conflict = await db.ServiceAppointments
                        .AsNoTracking()
                        .Where(a => a.AssignedCrewId == cid
                                    && a.ScheduledDate == d
                                    && a.Status != AppointmentStatus.Cancelled
                                    && a.Id != excludeAppointmentId
                                    && a.WindowStart < ce
                                    && cs < a.WindowEnd)
                        .Select(a => new { a.WindowStart, a.WindowEnd, Address = a.Property.StreetAddress })
                        .FirstOrDefaultAsync(ct);

                    if (conflict is not null)
                    {
                        errors[nameof(AppointmentInput.CrewId)] =
                            $"This crew is already booked {conflict.WindowStart:h:mm tt}-{conflict.WindowEnd:h:mm tt} that day " +
                            $"at {conflict.Address}. Choose a different time or crew.";
                    }
                }
            }
        }

        return errors;
    }

    private static void AddContractTermErrors(
        Dictionary<string, string> errors, ServiceContract contract, DateOnly? date)
    {
        if (date is not { } d || errors.ContainsKey(nameof(AppointmentInput.Date)))
            return;

        if (contract.StartDate is { } from && d < from)
            errors[nameof(AppointmentInput.Date)] =
                $"This contract does not start until {from:MMM d, yyyy}.";
        else if (contract.EndDate is { } to && d > to)
            errors[nameof(AppointmentInput.Date)] =
                $"This contract ended on {to:MMM d, yyyy}.";
    }

    /// <summary>The explanatory banner shown above the field errors (US-08 AC7).</summary>
    private static string SummarizeViolation(Dictionary<string, string> errors) =>
        errors.Count == 1
            ? errors.Values.First()
            : "This appointment breaks scheduling rules: " + string.Join(" ", errors.Values);

    // ----------------------------------------------------------------------------------------------
    // Helpers
    // ----------------------------------------------------------------------------------------------

    private static bool IsEditable(AppointmentStatus status) =>
        status is AppointmentStatus.Scheduled or AppointmentStatus.Delayed or AppointmentStatus.RescheduledFridayBuffer;

    private static Task<ServiceAppointment?> LoadForChangeAsync(
        GrassIsGreenerDbContext db, int appointmentId, CancellationToken ct) =>
        db.ServiceAppointments
            .Include(a => a.ServiceContract).ThenInclude(c => c.CustomerAccount)
            .Include(a => a.Property)
            .FirstOrDefaultAsync(a => a.Id == appointmentId, ct);

    private static async Task<SystemConfiguration> GetConfigAsync(GrassIsGreenerDbContext db, CancellationToken ct) =>
        await db.SystemConfigurations.AsNoTracking().OrderBy(c => c.Id).FirstOrDefaultAsync(ct)
        ?? new SystemConfiguration();

    private static string Describe(DateOnly date, TimeOnly start, TimeOnly end) =>
        $"{date:dddd, MMM d} ({start:h:mm tt}-{end:h:mm tt})";

    /// <summary>
    /// Tells the customer about a schedule change. The schedule change is already saved, so a delivery problem
    /// is reported to the administrator instead of undoing the change.
    /// </summary>
    private async Task<string> NotifyCustomerAsync(
        ServiceAppointment appointment, string subject, string detailSentence, CancellationToken ct)
    {
        var customer = appointment.ServiceContract.CustomerAccount;
        var body = $"Hello {customer.FullName},\n\nWe wanted to let you know that {detailSentence}\n\n" +
                   "Questions? Reply to this message or call our office.\n\nThe Grass is Greener";
        try
        {
            var outcome = await notifications.SendAsync(
                [new NotificationMessage(NotificationRecipientKind.Customer, customer.FullName,
                    customer.EmailAddress, subject, body)], ct);
            return outcome.Failed == 0
                ? " The customer was notified."
                : " The customer could not be notified (no valid email on file).";
        }
        catch (Exception)
        {
            return " The change was saved, but the customer notification failed.";
        }
    }

    private Task<EmployeeAccount?> RequireOfficeAdminAsync(
        GrassIsGreenerDbContext db, int employeeId, string action, int? appointmentId, CancellationToken ct) =>
        StaffAccess.RequireRoleAsync(db, timeProvider, employeeId, OfficeAdminOnly, action,
            nameof(ServiceAppointment), appointmentId?.ToString(), ct);
}
