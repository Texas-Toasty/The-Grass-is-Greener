using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Re-checks a signed-in employee against the database on each page request (FR-08.1, FR-08.2). If the account was
/// deactivated or its role changed since sign-in, the old cookie is rejected so the old permissions stop working
/// immediately instead of lasting until the cookie expires. Customer cookies are not affected.
/// </summary>
public static class StaffPrincipalValidator
{
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var roleClaim = principal?.FindFirst(ClaimTypes.Role)?.Value;

        // Customers carry the role "Customer", which is not an employee role.
        if (principal is null || roleClaim is null
            || !Enum.TryParse(roleClaim, ignoreCase: false, out EmployeeRole claimedRole)
            || !Enum.IsDefined(claimedRole))
        {
            return;
        }

        var employeeId = StaffClaims.GetEmployeeId(principal);
        var factory = context.HttpContext.RequestServices
            .GetRequiredService<IDbContextFactory<GrassIsGreenerDbContext>>();
        await using var db = await factory.CreateDbContextAsync(context.HttpContext.RequestAborted);

        var current = employeeId is null
            ? null
            : await db.EmployeeAccounts.AsNoTracking()
                .Where(e => e.Id == employeeId)
                .Select(e => new { e.IsActive, e.Role })
                .FirstOrDefaultAsync(context.HttpContext.RequestAborted);

        if (current is null || !current.IsActive || current.Role != claimedRole)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }
}
