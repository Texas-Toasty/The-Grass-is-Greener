using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>Form model for creating or editing an employee account.</summary>
public sealed class EmployeeInput
{
    [Required(ErrorMessage = "Please enter the employee's full name.")]
    [MaxLength(150, ErrorMessage = "Name must be 150 characters or fewer.")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please enter an email address.")]
    [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
    [MaxLength(254, ErrorMessage = "Email must be 254 characters or fewer.")]
    public string EmailAddress { get; set; } = string.Empty;

    public EmployeeRole Role { get; set; } = EmployeeRole.CrewMember;
}

/// <summary>
/// Employee account and role management for IT Specialists (FR-08.1, FR-08.2, UC-07, IR-08, DC-02).
/// Only <see cref="EmployeeAccount"/> rows are touched: IT Specialists can create, edit, deactivate and assign roles,
/// but this service (like the rest of the system) gives them no way to change customer invoices, payments, contracts
/// or request approvals. The role-to-permission mapping itself is fixed in code, so assigning a role is how
/// permissions are assigned and no one can invent new powers.
/// </summary>
public class EmployeeManagementService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider)
{
    private static readonly EmployeeRole[] ItOnly = [EmployeeRole.ItSpecialist];

    public async Task<StaffOperationResult<IReadOnlyList<EmployeeAccount>>> GetEmployeesAsync(
        int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actor = await StaffAccess.RequireRoleAsync(
            db, timeProvider, actorId, ItOnly, "Employee.ListDenied", nameof(EmployeeAccount), null, ct);
        if (actor is null)
            return StaffOperationResult<IReadOnlyList<EmployeeAccount>>.FromFailure(StaffOperationResult.Forbidden());

        var employees = await db.EmployeeAccounts.AsNoTracking()
            .OrderByDescending(e => e.IsActive).ThenBy(e => e.Role).ThenBy(e => e.FullName)
            .ToListAsync(ct);
        return StaffOperationResult<IReadOnlyList<EmployeeAccount>>.WithData(employees);
    }

    public async Task<StaffOperationResult> CreateEmployeeAsync(
        int actorId, EmployeeInput input, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actor = await StaffAccess.RequireRoleAsync(
            db, timeProvider, actorId, ItOnly, "Employee.CreateDenied", nameof(EmployeeAccount), null, ct);
        if (actor is null)
            return StaffOperationResult.Forbidden();

        var errors = await ValidateAsync(db, input, existingId: null, ct);
        if (errors.Count > 0)
            return StaffOperationResult.Invalid(errors);

        var employee = new EmployeeAccount
        {
            FullName = input.FullName.Trim(),
            EmailAddress = input.EmailAddress.Trim(),
            Role = input.Role,
            IsActive = true,
            CreatedAt = timeProvider.GetUtcNow()
        };
        db.EmployeeAccounts.Add(employee);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return StaffOperationResult.Invalid(new Dictionary<string, string>
            {
                [nameof(EmployeeInput.EmailAddress)] = "That email address is already used by another employee."
            });
        }

        StaffAccess.Audit(db, timeProvider, actor, "Employee.Created", nameof(EmployeeAccount),
            employee.Id.ToString(), $"{employee.FullName} <{employee.EmailAddress}> created as {employee.Role}.");
        await db.SaveChangesAsync(ct);
        return StaffOperationResult.Ok($"Employee account created for {employee.FullName} ({employee.Role}).", employee.Id);
    }

    /// <summary>Updates the name and email only; role changes go through <see cref="ChangeRoleAsync"/>.</summary>
    public async Task<StaffOperationResult> UpdateEmployeeAsync(
        int actorId, int employeeId, EmployeeInput input, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actor = await StaffAccess.RequireRoleAsync(
            db, timeProvider, actorId, ItOnly, "Employee.UpdateDenied", nameof(EmployeeAccount),
            employeeId.ToString(), ct);
        if (actor is null)
            return StaffOperationResult.Forbidden();

        var employee = await db.EmployeeAccounts.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (employee is null)
            return StaffOperationResult.NotFound("Employee account could not be found.");

        var errors = await ValidateAsync(db, input, employeeId, ct, checkRole: false);
        if (errors.Count > 0)
            return StaffOperationResult.Invalid(errors);

        var before = $"{employee.FullName} <{employee.EmailAddress}>";
        employee.FullName = input.FullName.Trim();
        employee.EmailAddress = input.EmailAddress.Trim();

        StaffAccess.Audit(db, timeProvider, actor, "Employee.Updated", nameof(EmployeeAccount),
            employee.Id.ToString(), $"{before} -> {employee.FullName} <{employee.EmailAddress}>.");

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return StaffOperationResult.Invalid(new Dictionary<string, string>
            {
                [nameof(EmployeeInput.EmailAddress)] = "That email address is already used by another employee."
            });
        }

        return StaffOperationResult.Ok("Employee account updated.", employee.Id);
    }

    /// <summary>Assigns a role (and therefore its permissions) to an employee (FR-08.1, FR-08.2).</summary>
    public async Task<StaffOperationResult> ChangeRoleAsync(
        int actorId, int employeeId, EmployeeRole newRole, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(newRole))
            return StaffOperationResult.RuleViolation("Unknown role.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actor = await StaffAccess.RequireRoleAsync(
            db, timeProvider, actorId, ItOnly, "Employee.RoleChangeDenied", nameof(EmployeeAccount),
            employeeId.ToString(), ct);
        if (actor is null)
            return StaffOperationResult.Forbidden();

        var employee = await db.EmployeeAccounts.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (employee is null)
            return StaffOperationResult.NotFound("Employee account could not be found.");

        if (employee.Role == newRole)
            return StaffOperationResult.Ok($"{employee.FullName} already has the {newRole} role.", employee.Id);

        // The company must always keep at least one active IT Specialist.
        if (await IsLastActiveItSpecialistAsync(db, employee, ct))
        {
            return StaffOperationResult.RuleViolation(
                "This is the last active IT Specialist account, so its role cannot be changed. Assign another IT Specialist first.");
        }

        // Keep crew records consistent: crew leaders and members are linked to a Crew.
        if (employee.Role == EmployeeRole.CrewLeader && await db.Crews.AnyAsync(c => c.CrewLeaderId == employee.Id, ct))
        {
            return StaffOperationResult.RuleViolation(
                "This employee currently leads a crew. Reassign the crew's leader before changing their role.");
        }

        if (employee.AssignedCrewId is not null && newRole != EmployeeRole.CrewMember)
        {
            return StaffOperationResult.RuleViolation(
                "This employee is a member of a crew. Remove them from the crew before changing their role.");
        }

        var oldRole = employee.Role;
        employee.Role = newRole;
        StaffAccess.Audit(db, timeProvider, actor, "Employee.RoleChanged", nameof(EmployeeAccount),
            employee.Id.ToString(), $"{employee.FullName}: {oldRole} -> {newRole}.");
        await db.SaveChangesAsync(ct);

        return StaffOperationResult.Ok(
            $"{employee.FullName} is now {newRole}. They will be signed out of their old role on their next page load.",
            employee.Id);
    }

    public async Task<StaffOperationResult> DeactivateAsync(int actorId, int employeeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actor = await StaffAccess.RequireRoleAsync(
            db, timeProvider, actorId, ItOnly, "Employee.DeactivateDenied", nameof(EmployeeAccount),
            employeeId.ToString(), ct);
        if (actor is null)
            return StaffOperationResult.Forbidden();

        var employee = await db.EmployeeAccounts.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (employee is null)
            return StaffOperationResult.NotFound("Employee account could not be found.");
        if (!employee.IsActive)
            return StaffOperationResult.Ok("That account is already deactivated.", employee.Id);

        // The last active IT Specialist can never be deactivated (accounts are deactivated, never deleted).
        if (await IsLastActiveItSpecialistAsync(db, employee, ct))
        {
            return StaffOperationResult.RuleViolation(
                "The last active IT Specialist account cannot be deactivated. Create or reactivate another IT Specialist first.");
        }

        employee.IsActive = false;
        employee.DeactivatedAt = timeProvider.GetUtcNow();
        StaffAccess.Audit(db, timeProvider, actor, "Employee.Deactivated", nameof(EmployeeAccount),
            employee.Id.ToString(), $"{employee.FullName} <{employee.EmailAddress}> deactivated.");
        await db.SaveChangesAsync(ct);

        return StaffOperationResult.Ok($"{employee.FullName} has been deactivated and can no longer sign in.", employee.Id);
    }

    public async Task<StaffOperationResult> ReactivateAsync(int actorId, int employeeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actor = await StaffAccess.RequireRoleAsync(
            db, timeProvider, actorId, ItOnly, "Employee.ReactivateDenied", nameof(EmployeeAccount),
            employeeId.ToString(), ct);
        if (actor is null)
            return StaffOperationResult.Forbidden();

        var employee = await db.EmployeeAccounts.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (employee is null)
            return StaffOperationResult.NotFound("Employee account could not be found.");
        if (employee.IsActive)
            return StaffOperationResult.Ok("That account is already active.", employee.Id);

        employee.IsActive = true;
        employee.DeactivatedAt = null;
        StaffAccess.Audit(db, timeProvider, actor, "Employee.Reactivated", nameof(EmployeeAccount),
            employee.Id.ToString(), $"{employee.FullName} <{employee.EmailAddress}> reactivated.");
        await db.SaveChangesAsync(ct);

        return StaffOperationResult.Ok($"{employee.FullName} has been reactivated.", employee.Id);
    }

    // ------------------------------------------------------------------------------------------------------

    private static async Task<bool> IsLastActiveItSpecialistAsync(
        GrassIsGreenerDbContext db, EmployeeAccount employee, CancellationToken ct)
    {
        if (employee.Role != EmployeeRole.ItSpecialist || !employee.IsActive)
            return false;

        return !await db.EmployeeAccounts.AnyAsync(
            e => e.Id != employee.Id && e.IsActive && e.Role == EmployeeRole.ItSpecialist, ct);
    }

    private static async Task<Dictionary<string, string>> ValidateAsync(
        GrassIsGreenerDbContext db, EmployeeInput input, int? existingId, CancellationToken ct, bool checkRole = true)
    {
        var errors = new Dictionary<string, string>();

        var name = input.FullName?.Trim() ?? string.Empty;
        if (name.Length == 0)
            errors[nameof(EmployeeInput.FullName)] = "Please enter the employee's full name.";
        else if (name.Length > 150)
            errors[nameof(EmployeeInput.FullName)] = "Name must be 150 characters or fewer.";

        var email = input.EmailAddress?.Trim() ?? string.Empty;
        if (email.Length == 0 || !new EmailAddressAttribute().IsValid(email))
            errors[nameof(EmployeeInput.EmailAddress)] = "Please enter a valid email address.";
        else if (email.Length > 254)
            errors[nameof(EmployeeInput.EmailAddress)] = "Email must be 254 characters or fewer.";
        else if (await db.EmployeeAccounts.AnyAsync(e => e.EmailAddress == email && e.Id != existingId, ct))
            errors[nameof(EmployeeInput.EmailAddress)] = "That email address is already used by another employee.";

        if (checkRole && !Enum.IsDefined(input.Role))
            errors[nameof(EmployeeInput.Role)] = "Please choose a valid role.";

        return errors;
    }
}
