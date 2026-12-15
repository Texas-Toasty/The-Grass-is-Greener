using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Minimal employee lookup used by the staff sign-in page. This is a development-grade stand-in until the
/// full employee account / RBAC story (US-17, FR-08) adds real credentials and role management.
/// </summary>
public class StaffAccountService(IDbContextFactory<GrassIsGreenerDbContext> dbFactory)
{
    public async Task<EmployeeAccount?> GetActiveEmployeeByEmailAsync(string email, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email))
            return null;

        var normalized = email.Trim();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.EmployeeAccounts
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.IsActive && e.EmailAddress == normalized, ct);
    }

    public async Task<IReadOnlyList<EmployeeAccount>> GetDemoEmployeesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.EmployeeAccounts
            .AsNoTracking()
            .Where(e => e.IsActive)
            .OrderBy(e => e.Role)
            .ThenBy(e => e.FullName)
            .ToListAsync(ct);
    }
}
