using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Data;

/// <summary>
/// Development-only seed data for the Office Administrator quote queue (US-07): sample employees and a
/// handful of pending quote requests covering the main states (same-day pending, overdue, commercial,
/// after-hours). Safe to run repeatedly.
/// </summary>
public static class StaffPortalSeeder
{
    public static async Task SeedAsync(GrassIsGreenerDbContext db, CancellationToken ct = default)
    {
        await EnsureEmployeeAsync(db, "Olivia Martin", "olivia.martin@grassisgreener.example",
            EmployeeRole.OfficeAdministrator, ct);
        // A non-admin account so role-based denial can be tested.
        await EnsureEmployeeAsync(db, "Carlos Rivera", "carlos.rivera@grassisgreener.example",
            EmployeeRole.CrewLeader, ct);
        // Jamie Chen is placed on Crew 1 by SchedulingDemoSeeder (which owns crew and job-assignment demo data).
        await EnsureEmployeeAsync(db, "Jamie Chen", "jamie.chen@grassisgreener.example",
            EmployeeRole.CrewMember, ct);
        // IT Specialist for employee management and system monitoring (US-17).
        await EnsureEmployeeAsync(db, "Imani Brooks", "imani.brooks@grassisgreener.example",
            EmployeeRole.ItSpecialist, ct);

        if (!await db.QuoteRequests.AnyAsync(q => q.ReferenceNumber.StartsWith("Q-DEMO"), ct))
        {
            var now = DateTimeOffset.UtcNow;
            db.QuoteRequests.AddRange(
                // Same-day, residential, email matches an existing seeded customer + property.
                Demo("Q-DEMO-0001", "Alex Johnson", "701-555-0142", "alex.johnson@example.com",
                    "1425 9th St S", "58103", PropertyType.Residential, ServiceCategory.Mowing,
                    now.AddMinutes(-90), now.AddHours(4), QuoteSlaStatus.PendingSameDay,
                    "Front and back lawn. Gate code 4412."),
                // Same-day, commercial: needs pricing/scheduling approval.
                Demo("Q-DEMO-0002", "Red River Property Management", "701-555-0177", "manager@redriverpm.example",
                    "300 Broadway N", "58102", PropertyType.Commercial, ServiceCategory.SnowRemoval,
                    now.AddHours(-3), now.AddHours(2), QuoteSlaStatus.PendingSameDay,
                    "Two parking lots and sidewalks, 24 units."),
                // Submitted after hours: no same-day deadline.
                Demo("Q-DEMO-0003", "Priya Nair", "218-555-0119", "priya.nair@example.com",
                    "2210 14th St S", "56560", PropertyType.Residential, ServiceCategory.Landscaping,
                    now.AddHours(-14), null, QuoteSlaStatus.NotApplicable,
                    "Looking to redo the front flower beds."),
                // Same-day deadline already passed and still no contact: shows as overdue.
                Demo("Q-DEMO-0004", "Jordan Lee", "701-555-0166", "jordan.lee@example.com",
                    "512 Elm Ct", "58078", PropertyType.Residential, ServiceCategory.Mowing,
                    now.AddHours(-22), now.AddHours(-17), QuoteSlaStatus.PendingSameDay,
                    null));
        }

        await db.SaveChangesAsync(ct);
    }

    private static async Task EnsureEmployeeAsync(
        GrassIsGreenerDbContext db, string name, string email, EmployeeRole role, CancellationToken ct)
    {
        if (await db.EmployeeAccounts.AnyAsync(e => e.EmailAddress == email, ct))
            return;

        db.EmployeeAccounts.Add(new EmployeeAccount
        {
            FullName = name,
            EmailAddress = email,
            Role = role,
            IsActive = true
        });
    }

    private static QuoteRequest Demo(
        string reference, string name, string phone, string email, string street, string zip,
        PropertyType propertyType, ServiceCategory service, DateTimeOffset submittedAt,
        DateTimeOffset? deadline, QuoteSlaStatus sla, string? notes) => new()
    {
        ReferenceNumber = reference,
        RequesterName = name,
        PhoneNumber = phone,
        EmailAddress = email,
        PropertyStreetAddress = street,
        PropertyZipCode = zip,
        PropertyType = propertyType,
        ServiceAreaValidated = true,
        PropertyNotes = notes,
        RequestedServiceCategory = service,
        ContractType = service == ServiceCategory.Landscaping
            ? ContractTermType.LandscapingProjectScope
            : ContractTermType.SeasonalRecurring,
        SubmittedAt = submittedAt,
        BusinessDaySlaDeadline = deadline,
        SlaStatus = sla,
        ReviewStatus = QuoteReviewStatus.PendingOfficeReview,
        RequiresCommercialApproval = propertyType == PropertyType.Commercial
    };
}
