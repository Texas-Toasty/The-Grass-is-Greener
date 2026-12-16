using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Server-side role gate used by staff services (DC-01, FR-08.2). Confirms the acting employee exists, is active
/// and holds one of the allowed roles; otherwise the denial is written to the audit log (FR-08.3).
/// </summary>
public static class StaffAccess
{
    public static async Task<EmployeeAccount?> RequireRoleAsync(
        GrassIsGreenerDbContext db,
        TimeProvider timeProvider,
        int employeeId,
        EmployeeRole[] allowedRoles,
        string action,
        string targetEntity,
        string? targetEntityId,
        CancellationToken ct)
    {
        var employee = await db.EmployeeAccounts.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (employee is { IsActive: true } && allowedRoles.Contains(employee.Role))
            return employee;

        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = timeProvider.GetUtcNow(),
            ActorEmployeeId = employee?.Id,
            ActorIdentifier = employee?.EmailAddress,
            ActorRole = employee?.Role.ToString() ?? "Unknown",
            ActionPerformed = action,
            TargetEntity = targetEntity,
            TargetEntityId = targetEntityId,
            AuthorizationOutcome = AuditAuthorizationOutcome.Denied,
            Details = "Role not permitted: " + string.Join(", ", allowedRoles) + " required."
        });
        await db.SaveChangesAsync(ct);
        return null;
    }

    public static void Audit(
        GrassIsGreenerDbContext db, TimeProvider timeProvider, EmployeeAccount actor, string action,
        string targetEntity, string? targetEntityId, string? details)
    {
        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = timeProvider.GetUtcNow(),
            ActorEmployeeId = actor.Id,
            ActorIdentifier = actor.EmailAddress,
            ActorRole = actor.Role.ToString(),
            ActionPerformed = action,
            TargetEntity = targetEntity,
            TargetEntityId = targetEntityId,
            AuthorizationOutcome = AuditAuthorizationOutcome.Succeeded,
            Details = details is { Length: > 2000 } ? details[..2000] : details
        });
    }
}
