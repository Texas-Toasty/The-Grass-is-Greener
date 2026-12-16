using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Data;

/// <summary>
/// Development-only demo data for the Master Schedule, schedule concerns and weather alerts (US-08, US-09, US-10):
/// two crews with leaders and members, a few customers with appointments on the next routine day, and two pending
/// schedule concerns. Safe to run repeatedly; each block only runs when its data is missing.
/// </summary>
public static class SchedulingDemoSeeder
{
    private const string Crew1LeaderEmail = "carlos.rivera@grassisgreener.example";

    public static async Task SeedAsync(GrassIsGreenerDbContext db, CancellationToken ct = default)
    {
        var crew1 = await EnsureCrewAsync(db, "Crew 1 - Fargo", "Fargo", Crew1LeaderEmail,
            [("Mia Thompson", "mia.thompson@grassisgreener.example"),
             ("Eli Brooks", "eli.brooks@grassisgreener.example"),
             ("Jamie Chen", "jamie.chen@grassisgreener.example")], ct);

        var dana = await GetOrCreateEmployeeAsync(db, "Dana Whitfield",
            "dana.whitfield@grassisgreener.example", EmployeeRole.CrewLeader, ct);
        var crew2 = await EnsureCrewAsync(db, "Crew 2 - Moorhead", "Moorhead", dana.EmailAddress,
            [("Sam Ortiz", "sam.ortiz@grassisgreener.example")], ct);

        var today = DateOnly.FromDateTime(Services.BusinessTime.ToCentral(DateTimeOffset.UtcNow).DateTime);
        var routineDay = NextRoutineBusinessDay(today);

        // Put the existing demo customer's upcoming jobs on Crew 1 so the schedule is not empty.
        var mia = await db.EmployeeAccounts.FirstAsync(e => e.EmailAddress == "mia.thompson@grassisgreener.example", ct);
        var unassigned = await db.ServiceAppointments
            .Where(a => a.Status == AppointmentStatus.Scheduled && a.AssignedCrewId == null)
            .ToListAsync(ct);
        foreach (var appointment in unassigned)
        {
            appointment.AssignedCrewId = crew1.Id;
            appointment.AssignedCrewMemberId = mia.Id;
        }

        await EnsureCustomerWithJobAsync(db, "Taylor Brooks", "taylor.brooks@example.com", "701-555-0188",
            CustomerType.Residential, PropertyType.Residential, "908 11th St S", "56560",
            routineDay, new TimeOnly(13, 0), new TimeOnly(14, 0), crew2.Id, ct);
        await EnsureCustomerWithJobAsync(db, "Maple Ridge Condos", "manager@mapleridge.example", "701-555-0121",
            CustomerType.Commercial, PropertyType.Commercial, "4100 Maple Ridge Dr", "58104",
            routineDay, new TimeOnly(10, 0), new TimeOnly(12, 0), crew1.Id, ct);

        // Jamie Chen (US-11 crew member demo account) takes Crew 1 jobs that have no member yet.
        var jamie = await db.EmployeeAccounts.FirstAsync(e => e.EmailAddress == "jamie.chen@grassisgreener.example", ct);
        var memberless = await db.ServiceAppointments
            .Where(a => a.AssignedCrewId == crew1.Id && a.AssignedCrewMemberId == null && a.Status == AppointmentStatus.Scheduled)
            .ToListAsync(ct);
        foreach (var appointment in memberless)
            appointment.AssignedCrewMemberId = jamie.Id;

        await db.SaveChangesAsync(ct);

        if (!await db.CrewReports.AnyAsync(r => r.Category == CrewReportCategory.ScheduleEditSuggestion, ct))
        {
            var leader = await db.EmployeeAccounts.FirstAsync(e => e.EmailAddress == Crew1LeaderEmail, ct);
            var firstJob = await db.ServiceAppointments
                .Where(a => a.AssignedCrewId == crew1.Id && a.Status == AppointmentStatus.Scheduled)
                .OrderBy(a => a.ScheduledDate).ThenBy(a => a.WindowStart)
                .FirstOrDefaultAsync(ct);

            db.CrewReports.AddRange(
                new CrewReport
                {
                    SubmittedByEmployeeId = mia.Id,
                    ServiceAppointmentId = firstJob?.Id,
                    Category = CrewReportCategory.ScheduleEditSuggestion,
                    Details = "Heavy snow is forecast and the 3 PM job needs more time than the window allows. " +
                              "Suggest moving it to the following morning.",
                    ProposedScheduledDate = NextRoutineBusinessDay(routineDay.AddDays(1)),
                    SubmittedAt = DateTimeOffset.UtcNow.AddHours(-3),
                    ReviewStatus = ReportReviewStatus.Pending
                },
                new CrewReport
                {
                    SubmittedByEmployeeId = leader.Id,
                    Category = CrewReportCategory.ScheduleEditSuggestion,
                    Details = "Our truck is booked for service on Thursday afternoon. Please avoid scheduling " +
                              "Crew 1 after 2 PM that day.",
                    SubmittedAt = DateTimeOffset.UtcNow.AddHours(-1),
                    ReviewStatus = ReportReviewStatus.Pending
                });
            await db.SaveChangesAsync(ct);
        }
    }

    private static async Task<EmployeeAccount> GetOrCreateEmployeeAsync(
        GrassIsGreenerDbContext db, string name, string email, EmployeeRole role, CancellationToken ct)
    {
        var existing = await db.EmployeeAccounts.FirstOrDefaultAsync(e => e.EmailAddress == email, ct);
        if (existing is not null)
            return existing;

        var created = new EmployeeAccount { FullName = name, EmailAddress = email, Role = role, IsActive = true };
        db.EmployeeAccounts.Add(created);
        await db.SaveChangesAsync(ct);
        return created;
    }

    private static async Task<Crew> EnsureCrewAsync(
        GrassIsGreenerDbContext db, string name, string zone, string leaderEmail,
        (string Name, string Email)[] members, CancellationToken ct)
    {
        var leader = await db.EmployeeAccounts.FirstAsync(e => e.EmailAddress == leaderEmail, ct);
        var crew = await db.Crews.FirstOrDefaultAsync(c => c.Name == name, ct);
        if (crew is null)
        {
            crew = new Crew { Name = name, LocationZone = zone, CrewLeaderId = leader.Id };
            db.Crews.Add(crew);
            await db.SaveChangesAsync(ct);
        }

        foreach (var (memberName, memberEmail) in members)
        {
            var member = await GetOrCreateEmployeeAsync(db, memberName, memberEmail, EmployeeRole.CrewMember, ct);
            if (member.AssignedCrewId != crew.Id)
            {
                member.AssignedCrewId = crew.Id;
                await db.SaveChangesAsync(ct);
            }
        }

        return crew;
    }

    private static async Task EnsureCustomerWithJobAsync(
        GrassIsGreenerDbContext db, string name, string email, string phone, CustomerType customerType,
        PropertyType propertyType, string street, string zip, DateOnly date, TimeOnly start, TimeOnly end,
        int crewId, CancellationToken ct)
    {
        if (await db.CustomerAccounts.AnyAsync(c => c.EmailAddress == email, ct))
            return;

        var account = new CustomerAccount
        {
            CustomerType = customerType,
            FullName = name,
            PhoneNumber = phone,
            EmailAddress = email,
            AccountStatus = CustomerAccountStatus.Active,
            Properties =
            [
                new Property
                {
                    StreetAddress = street,
                    ZipCode = zip,
                    ServiceAreaValidated = true,
                    PropertyType = propertyType
                }
            ]
        };
        db.CustomerAccounts.Add(account);
        await db.SaveChangesAsync(ct);

        var property = account.Properties.First();
        db.ServiceContracts.Add(new ServiceContract
        {
            CustomerAccountId = account.Id,
            PropertyId = property.Id,
            ServiceCategory = ServiceCategory.SnowRemoval,
            SeasonalTerm = ContractTermType.SeasonalRecurring,
            TermDescription = "Winter 2026-2027 Seasonal Snow Removal",
            ApprovedPricing = customerType == CustomerType.Commercial ? 180.00m : 40.00m,
            ContractStatus = ServiceContractStatus.Active,
            StartDate = new DateOnly(2026, 11, 1),
            EndDate = new DateOnly(2027, 4, 15),
            Appointments =
            [
                new ServiceAppointment
                {
                    PropertyId = property.Id,
                    AssignedCrewId = crewId,
                    ScheduledDate = date,
                    WindowStart = start,
                    WindowEnd = end,
                    Status = AppointmentStatus.Scheduled
                }
            ]
        });
        await db.SaveChangesAsync(ct);
    }

    private static DateOnly NextRoutineBusinessDay(DateOnly date)
    {
        var current = date;
        while (current.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday)
            current = current.AddDays(1);
        return current;
    }
}
