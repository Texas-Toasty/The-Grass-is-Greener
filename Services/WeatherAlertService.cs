using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>Form model for composing a weather alert (FR-03.6).</summary>
public sealed class WeatherAlertInput
{
    public DateOnly? AffectedDate { get; set; }

    /// <summary>Optional crew location zone filter; empty means all zones.</summary>
    public string? Zone { get; set; }

    public WeatherAlertRecipientScope Scope { get; set; } = WeatherAlertRecipientScope.BothCustomersAndCrews;

    public string Message { get; set; } = string.Empty;

    /// <summary>Append each customer's affected appointment(s) so the alert states the schedule impact.</summary>
    public bool IncludeAppointmentDetails { get; set; } = true;

    /// <summary>Recipients the administrator kept selected after previewing. Only affected people are honoured.</summary>
    public List<int> SelectedCustomerIds { get; set; } = [];

    public List<int> SelectedEmployeeIds { get; set; } = [];
}

public sealed record AffectedCustomer(int Id, string Name, string Email, IReadOnlyList<string> Appointments);

public sealed record AffectedEmployee(int Id, string Name, string Email, EmployeeRole Role, string CrewName, int CrewJobCount);

public sealed record AffectedRecipients(
    IReadOnlyList<AffectedCustomer> Customers, IReadOnlyList<AffectedEmployee> Employees);

public sealed record WeatherAlertSummary(
    int Id,
    DateTimeOffset DispatchedAt,
    DateOnly AffectedDate,
    string? Zone,
    WeatherAlertRecipientScope Scope,
    string Message,
    string IssuedBy,
    AlertDeliveryStatus DeliveryStatus,
    int Sent,
    int Failed);

public sealed record AlertDelivery(
    string RecipientName,
    string RecipientEmail,
    NotificationRecipientKind Kind,
    NotificationDispatchStatus Status,
    string? FailureReason);

/// <summary>
/// Composes and sends weather alerts to affected customers and crews (US-10; FR-03.6; BR-04).
/// "Affected" means a customer with an appointment, or a crew member/leader whose crew has an appointment,
/// on the alert's date (and in its zone when one is chosen). Delivery goes through <see cref="INotificationService"/>.
/// </summary>
public class WeatherAlertService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider,
    INotificationService notifications)
{
    private static readonly EmployeeRole[] OfficeAdminOnly = [EmployeeRole.OfficeAdministrator];

    private DateOnly TodayCentral() =>
        DateOnly.FromDateTime(BusinessTime.ToCentral(timeProvider.GetUtcNow()).DateTime);

    public async Task<StaffOperationResult<IReadOnlyList<string>>> GetZonesAsync(
        int employeeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await RequireOfficeAdminAsync(db, employeeId, "WeatherAlert.ViewZones", ct) is null)
            return StaffOperationResult<IReadOnlyList<string>>.FromFailure(StaffOperationResult.Forbidden());

        IReadOnlyList<string> zones = await db.Crews.AsNoTracking()
            .Select(c => c.LocationZone).Distinct().OrderBy(z => z).ToListAsync(ct);
        return StaffOperationResult<IReadOnlyList<string>>.WithData(zones);
    }

    // ----------------------------------------------------------------------------------------------
    // Who is affected (AC 2)
    // ----------------------------------------------------------------------------------------------

    public async Task<StaffOperationResult<AffectedRecipients>> PreviewRecipientsAsync(
        int employeeId, DateOnly date, string? zone, WeatherAlertRecipientScope scope, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await RequireOfficeAdminAsync(db, employeeId, "WeatherAlert.PreviewRecipients", ct) is null)
            return StaffOperationResult<AffectedRecipients>.FromFailure(StaffOperationResult.Forbidden());

        if (date < TodayCentral())
        {
            return StaffOperationResult<AffectedRecipients>.FromFailure(
                StaffOperationResult.Invalid(new Dictionary<string, string>
                {
                    [nameof(WeatherAlertInput.AffectedDate)] = "The affected date cannot be in the past."
                }));
        }

        return StaffOperationResult<AffectedRecipients>.WithData(
            await ComputeAffectedAsync(db, date, zone, scope, ct));
    }

    private static async Task<AffectedRecipients> ComputeAffectedAsync(
        GrassIsGreenerDbContext db, DateOnly date, string? zone, WeatherAlertRecipientScope scope, CancellationToken ct)
    {
        var zoneFilter = string.IsNullOrWhiteSpace(zone) ? null : zone.Trim();

        var query = db.ServiceAppointments
            .AsNoTracking()
            .Where(a => a.ScheduledDate == date
                        && a.Status != AppointmentStatus.Cancelled
                        && a.Status != AppointmentStatus.Completed
                        && a.Status != AppointmentStatus.SuspendedServiceHold);
        if (zoneFilter is not null)
            query = query.Where(a => a.AssignedCrew != null && a.AssignedCrew.LocationZone == zoneFilter);

        var rows = await query
            .Select(a => new
            {
                a.WindowStart,
                a.WindowEnd,
                Service = a.ServiceContract.ServiceCategory,
                Address = a.Property.StreetAddress,
                CustomerId = a.ServiceContract.CustomerAccountId,
                CustomerName = a.ServiceContract.CustomerAccount.FullName,
                CustomerEmail = a.ServiceContract.CustomerAccount.EmailAddress,
                a.AssignedCrewId
            })
            .ToListAsync(ct);

        var includeCustomers = scope is WeatherAlertRecipientScope.AffectedCustomers
            or WeatherAlertRecipientScope.BothCustomersAndCrews;
        var includeCrews = scope is WeatherAlertRecipientScope.AffectedCrews
            or WeatherAlertRecipientScope.BothCustomersAndCrews;

        var customers = new List<AffectedCustomer>();
        if (includeCustomers)
        {
            customers = rows
                .GroupBy(r => r.CustomerId)
                .Select(g => new AffectedCustomer(
                    g.Key,
                    g.First().CustomerName,
                    g.First().CustomerEmail,
                    g.OrderBy(r => r.WindowStart)
                        .Select(r => $"{QuoteDisplay.ServiceLabel(r.Service)} at {r.Address}, " +
                                     $"{r.WindowStart:h:mm tt}-{r.WindowEnd:h:mm tt}")
                        .ToList()))
                .OrderBy(c => c.Name)
                .ToList();
        }

        var employees = new List<AffectedEmployee>();
        if (includeCrews)
        {
            var jobsByCrew = rows.Where(r => r.AssignedCrewId != null)
                .GroupBy(r => r.AssignedCrewId!.Value)
                .ToDictionary(g => g.Key, g => g.Count());
            var crewIds = jobsByCrew.Keys.ToList();

            if (crewIds.Count > 0)
            {
                var crews = await db.Crews.AsNoTracking()
                    .Where(c => crewIds.Contains(c.Id))
                    .Include(c => c.Members)
                    .Include(c => c.CrewLeader)
                    .ToListAsync(ct);

                var seen = new HashSet<int>();
                foreach (var crew in crews)
                {
                    var people = crew.Members.ToList();
                    if (crew.CrewLeader is not null && people.All(p => p.Id != crew.CrewLeader.Id))
                        people.Add(crew.CrewLeader);

                    foreach (var person in people.Where(p => p.IsActive))
                    {
                        if (seen.Add(person.Id))
                        {
                            employees.Add(new AffectedEmployee(
                                person.Id, person.FullName, person.EmailAddress, person.Role,
                                crew.Name, jobsByCrew[crew.Id]));
                        }
                    }
                }
                employees = employees.OrderBy(e => e.CrewName).ThenBy(e => e.Name).ToList();
            }
        }

        return new AffectedRecipients(customers, employees);
    }

    // ----------------------------------------------------------------------------------------------
    // Compose and send (AC 1, 3, 4, 5)
    // ----------------------------------------------------------------------------------------------

    public async Task<StaffOperationResult> SendAlertAsync(
        int employeeId, WeatherAlertInput input, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var admin = await RequireOfficeAdminAsync(db, employeeId, "WeatherAlert.Send", ct);
        if (admin is null)
            return StaffOperationResult.Forbidden("Only Office Administrators can send weather alerts.");

        var errors = new Dictionary<string, string>();
        var message = input.Message?.Trim() ?? string.Empty;
        if (message.Length == 0)
            errors[nameof(WeatherAlertInput.Message)] = "Please write the alert message.";
        else if (message.Length > 1500)
            errors[nameof(WeatherAlertInput.Message)] = "The alert message must be 1500 characters or fewer.";

        if (input.AffectedDate is null)
            errors[nameof(WeatherAlertInput.AffectedDate)] = "Choose the date affected by the weather.";
        else if (input.AffectedDate.Value < TodayCentral())
            errors[nameof(WeatherAlertInput.AffectedDate)] = "The affected date cannot be in the past.";
        if (!Enum.IsDefined(input.Scope))
            errors[nameof(WeatherAlertInput.Scope)] = "Choose who should receive the alert.";
        if (errors.Count > 0)
            return StaffOperationResult.Invalid(errors);

        var date = input.AffectedDate!.Value;
        var zone = string.IsNullOrWhiteSpace(input.Zone) ? null : input.Zone.Trim();
        if (zone is { Length: > 100 })
            return StaffOperationResult.Invalid(new Dictionary<string, string>
            {
                [nameof(WeatherAlertInput.Zone)] = "Zone is too long."
            });

        // Recompute on the server and intersect with the selection: an alert can only go to people who are
        // actually affected, regardless of what the browser submitted.
        var affected = await ComputeAffectedAsync(db, date, zone, input.Scope, ct);
        var customers = affected.Customers.Where(c => input.SelectedCustomerIds.Contains(c.Id)).ToList();
        var employees = affected.Employees.Where(e => input.SelectedEmployeeIds.Contains(e.Id)).ToList();

        if (customers.Count + employees.Count == 0)
            return StaffOperationResult.RuleViolation(
                "No recipients are selected. Preview the affected customers and crews and keep at least one selected.");

        var alert = new WeatherAlert
        {
            IssuedByEmployeeId = admin.Id,
            Message = message,
            AffectedDate = date,
            AffectedZone = zone,
            RecipientScope = input.Scope,
            DispatchedAt = timeProvider.GetUtcNow(),
            DeliveryStatus = AlertDeliveryStatus.Queued
        };
        db.WeatherAlerts.Add(alert);
        await db.SaveChangesAsync(ct);

        var subject = $"Weather alert for {date:dddd, MMM d}";
        var outgoing = new List<NotificationMessage>();

        foreach (var customer in customers)
        {
            var body = $"Hello {customer.Name},\n\n{message}\n\n";
            if (input.IncludeAppointmentDetails && customer.Appointments.Count > 0)
            {
                body += $"Your appointment(s) on {date:dddd, MMM d} that may be affected:\n" +
                        string.Join("\n", customer.Appointments.Select(a => "- " + a)) + "\n\n";
            }
            body += "We will contact you if your service needs to be rescheduled.\n\nThe Grass is Greener";
            outgoing.Add(new NotificationMessage(
                NotificationRecipientKind.Customer, customer.Name, customer.Email, subject, body, alert.Id));
        }

        foreach (var employee in employees)
        {
            var body = $"Hello {employee.Name},\n\n{message}\n\n" +
                       $"{employee.CrewName} has {employee.CrewJobCount} job(s) scheduled on {date:dddd, MMM d}. " +
                       "Watch for schedule updates from the office.\n\nThe Grass is Greener";
            outgoing.Add(new NotificationMessage(
                NotificationRecipientKind.Employee, employee.Name, employee.Email, subject, body, alert.Id));
        }

        NotificationBatchResult outcome;
        try
        {
            outcome = await notifications.SendAsync(outgoing, ct);
        }
        catch (Exception)
        {
            outcome = new NotificationBatchResult(0, outgoing.Count);
        }

        alert.DeliveryStatus = outcome.Failed == 0
            ? AlertDeliveryStatus.Sent
            : outcome.Sent == 0 ? AlertDeliveryStatus.Failed : AlertDeliveryStatus.PartiallyFailed;

        StaffAccess.Audit(db, timeProvider, admin, "WeatherAlert.Sent", nameof(WeatherAlert), alert.Id.ToString(),
            $"Date {date:yyyy-MM-dd}; zone {zone ?? "all"}; {customers.Count} customer(s), {employees.Count} employee(s); " +
            $"sent {outcome.Sent}, failed {outcome.Failed}");
        await db.SaveChangesAsync(ct);

        var text = $"Alert sent to {customers.Count} customer(s) and {employees.Count} crew member(s).";
        if (outcome.Failed > 0)
            text += $" {outcome.Failed} message(s) could not be delivered; see the delivery details below.";
        return outcome.Sent == 0
            ? StaffOperationResult.RuleViolation("The alert was saved but none of the messages could be delivered.")
            : StaffOperationResult.Ok(text, alert.Id);
    }

    // ----------------------------------------------------------------------------------------------
    // History and delivery status
    // ----------------------------------------------------------------------------------------------

    public async Task<StaffOperationResult<IReadOnlyList<WeatherAlertSummary>>> GetRecentAlertsAsync(
        int employeeId, int take = 10, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await RequireOfficeAdminAsync(db, employeeId, "WeatherAlert.ViewHistory", ct) is null)
            return StaffOperationResult<IReadOnlyList<WeatherAlertSummary>>.FromFailure(StaffOperationResult.Forbidden());

        var alerts = await db.WeatherAlerts.AsNoTracking()
            .OrderByDescending(a => a.DispatchedAt)
            .Take(take)
            .Select(a => new
            {
                a.Id,
                a.DispatchedAt,
                a.AffectedDate,
                a.AffectedZone,
                a.RecipientScope,
                a.Message,
                IssuedBy = a.IssuedByEmployee.FullName,
                a.DeliveryStatus
            })
            .ToListAsync(ct);

        var ids = alerts.Select(a => a.Id).ToList();
        var counts = await db.NotificationLogs.AsNoTracking()
            .Where(n => n.WeatherAlertId != null && ids.Contains(n.WeatherAlertId.Value))
            .GroupBy(n => new { AlertId = n.WeatherAlertId!.Value, n.Status })
            .Select(g => new { g.Key.AlertId, g.Key.Status, Count = g.Count() })
            .ToListAsync(ct);

        IReadOnlyList<WeatherAlertSummary> summaries = alerts
            .Select(a => new WeatherAlertSummary(
                a.Id, a.DispatchedAt, a.AffectedDate, a.AffectedZone, a.RecipientScope, a.Message, a.IssuedBy,
                a.DeliveryStatus,
                counts.Where(c => c.AlertId == a.Id && c.Status == NotificationDispatchStatus.Sent).Sum(c => c.Count),
                counts.Where(c => c.AlertId == a.Id && c.Status == NotificationDispatchStatus.Failed).Sum(c => c.Count)))
            .ToList();
        return StaffOperationResult<IReadOnlyList<WeatherAlertSummary>>.WithData(summaries);
    }

    public async Task<StaffOperationResult<IReadOnlyList<AlertDelivery>>> GetDeliveriesAsync(
        int employeeId, int alertId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await RequireOfficeAdminAsync(db, employeeId, "WeatherAlert.ViewDeliveries", ct) is null)
            return StaffOperationResult<IReadOnlyList<AlertDelivery>>.FromFailure(StaffOperationResult.Forbidden());

        IReadOnlyList<AlertDelivery> deliveries = await db.NotificationLogs.AsNoTracking()
            .Where(n => n.WeatherAlertId == alertId)
            .OrderBy(n => n.RecipientKind).ThenBy(n => n.RecipientName)
            .Select(n => new AlertDelivery(
                n.RecipientName, n.RecipientEmail, n.RecipientKind, n.Status, n.FailureReason))
            .ToListAsync(ct);
        return StaffOperationResult<IReadOnlyList<AlertDelivery>>.WithData(deliveries);
    }

    private Task<EmployeeAccount?> RequireOfficeAdminAsync(
        GrassIsGreenerDbContext db, int employeeId, string action, CancellationToken ct) =>
        StaffAccess.RequireRoleAsync(db, timeProvider, employeeId, OfficeAdminOnly, action,
            nameof(WeatherAlert), null, ct);
}
