using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Data;

/// <summary>
/// Idempotently seeds approved Fargo-Moorhead service zip codes (BR-02), default system parameters (NFR-06),
/// and sample residential and commercial customer accounts for local development and testing.
/// </summary>
public static class CustomerPortalSeeder
{
    public static async Task SeedAsync(GrassIsGreenerDbContext db, CancellationToken ct = default)
    {
        if (!await db.ApprovedServiceZipCodes.AnyAsync(ct))
        {
            db.ApprovedServiceZipCodes.AddRange(
                CreateZip("58102", "Fargo", "ND"),
                CreateZip("58103", "Fargo", "ND"),
                CreateZip("58104", "Fargo", "ND"),
                CreateZip("58105", "Fargo", "ND"),
                CreateZip("58078", "West Fargo", "ND"),
                CreateZip("58047", "Horace", "ND"),
                CreateZip("56560", "Moorhead", "MN"),
                CreateZip("56529", "Dilworth", "MN"));
        }

        if (!await db.SystemConfigurations.AnyAsync(ct))
        {
            db.SystemConfigurations.Add(new SystemConfiguration
            {
                CancellationFeeAmount = 25.00m,
                LateFeeAmount = 15.00m
            });
        }

        if (!await db.CustomerAccounts.AnyAsync(ct))
        {
            var residential = new CustomerAccount
            {
                CustomerType = CustomerType.Residential,
                FullName = "Alex Johnson",
                PhoneNumber = "701-555-0142",
                EmailAddress = "alex.johnson@example.com",
                BillingProfileReference = "pm_visa_4242",
                AccountStatus = CustomerAccountStatus.Active,
                Properties =
                [
                    new Property
                    {
                        StreetAddress = "1425 9th St S",
                        ZipCode = "58103",
                        ServiceAreaValidated = true,
                        PropertyType = PropertyType.Residential,
                        SpecialInstructions = "Please latch the backyard gate after mowing; dog in yard on Tuesdays."
                    }
                ]
            };

            var commercial = new CustomerAccount
            {
                CustomerType = CustomerType.Commercial,
                FullName = "Morgan Lee (Fargo Commercial Properties)",
                PhoneNumber = "701-555-0198",
                EmailAddress = "morgan.lee@fargoproperties.example.com",
                BillingProfileReference = "acct_corp_8810",
                AccountStatus = CustomerAccountStatus.Active,
                Properties =
                [
                    new Property
                    {
                        StreetAddress = "210 Broadway N",
                        ZipCode = "58102",
                        ServiceAreaValidated = true,
                        PropertyType = PropertyType.Commercial,
                        SpecialInstructions = "Clear front sidewalk and accessible ramp before 7:30 AM."
                    },
                    new Property
                    {
                        StreetAddress = "840 13th Ave E",
                        ZipCode = "58078",
                        ServiceAreaValidated = true,
                        PropertyType = PropertyType.Commercial,
                        SpecialInstructions = "North loading dock lot only; avoid employee parking row."
                    }
                ]
            };

            db.CustomerAccounts.AddRange(residential, commercial);
        }

        await db.SaveChangesAsync(ct);
    }

    private static ApprovedServiceZipCode CreateZip(string zip, string city, string state) =>
        new() { ZipCode = zip, City = city, State = state, IsActive = true };
}
