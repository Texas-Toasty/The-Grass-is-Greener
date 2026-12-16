using System.Security.Claims;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Reads the signed-in employee's identifier from the authentication cookie claims.
/// </summary>
public static class StaffClaims
{
    public static int? GetEmployeeId(ClaimsPrincipal user)
    {
        var raw = user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return int.TryParse(raw, out var id) ? id : null;
    }
}
