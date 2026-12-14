using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Data;

/// <summary>
/// Seeds reference data the application needs to run: the public service catalog (FR-01.1),
/// approved Fargo-Moorhead zip codes (BR-02) and default configurable parameters (NFR-06).
/// Only inserts into tables that are empty, so it is safe to run on every startup.
///
/// NOTE: Prices, fee amounts and zip codes below are PLACEHOLDERS. The SRS intentionally leaves
/// these as management-supplied configuration (Section 2.5, "Prices and Fees"). Replace them with
/// the real values once the company confirms them.
/// </summary>
public static class DbSeeder
{
    public static async Task SeedAsync(GrassIsGreenerDbContext db, CancellationToken ct = default)
    {
        if (!await db.ServiceOfferings.AnyAsync(ct))
        {
            db.ServiceOfferings.AddRange(
                new ServiceOffering
                {
                    Name = "Lawn Mowing",
                    ServiceCategory = ServiceCategory.Mowing,
                    Description = "Weekly mowing, edging, trimming and clean-up throughout the growing season.",
                    StandardBasePrice = 45.00m,
                    PricingUnit = "per visit",
                    RequiresSeasonalContract = true
                },
                new ServiceOffering
                {
                    Name = "Snow Removal",
                    ServiceCategory = ServiceCategory.SnowRemoval,
                    Description = "Driveway, walkway and lot clearing after snowfall throughout the winter season.",
                    StandardBasePrice = 40.00m,
                    PricingUnit = "per visit",
                    RequiresSeasonalContract = true
                },
                new ServiceOffering
                {
                    Name = "Landscaping",
                    ServiceCategory = ServiceCategory.Landscaping,
                    Description = "Planting, mulching, garden beds and other projects, priced and scheduled under an approved project scope.",
                    StandardBasePrice = 250.00m,
                    PricingUnit = "per project",
                    RequiresSeasonalContract = false
                });
        }

        if (!await db.ApprovedServiceZipCodes.AnyAsync(ct))
        {
            db.ApprovedServiceZipCodes.AddRange(
                Zip("58102", "Fargo", "ND"),
                Zip("58103", "Fargo", "ND"),
                Zip("58104", "Fargo", "ND"),
                Zip("58105", "Fargo", "ND"),
                Zip("58078", "West Fargo", "ND"),
                Zip("58047", "Horace", "ND"),
                Zip("56560", "Moorhead", "MN"),
                Zip("56529", "Dilworth", "MN"));
        }

        if (!await db.SystemConfigurations.AnyAsync(ct))
        {
            db.SystemConfigurations.Add(new SystemConfiguration
            {
                CancellationFeeAmount = 25.00m,
                LateFeeAmount = 15.00m
            });
        }

        await db.SaveChangesAsync(ct);
    }

    private static ApprovedServiceZipCode Zip(string zip, string city, string state) =>
        new() { ZipCode = zip, City = city, State = state, IsActive = true };
}
