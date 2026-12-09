using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Immutable security, authorization, and schedule-change audit entry (Section 3.4.10, 3.8, FR-08.3, DC-04).
/// </summary>
[Table("AuditLogs")]
[Index(nameof(Timestamp))]
public class AuditLog
{
    [Key]
    public long Id { get; set; }

    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Nullable to allow recording system timer events, customer events, or unauthenticated access attempts (Section 3.8).
    /// </summary>
    public int? ActorEmployeeId { get; set; }

    [ForeignKey(nameof(ActorEmployeeId))]
    [InverseProperty(nameof(EmployeeAccount.AuditLogs))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public EmployeeAccount? ActorEmployee { get; set; }

    [MaxLength(254)]
    public string? ActorIdentifier { get; set; }

    [Required]
    [MaxLength(64)]
    public string ActorRole { get; set; } = string.Empty;

    [Required]
    [MaxLength(150)]
    public string ActionPerformed { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string TargetEntity { get; set; } = string.Empty;

    [MaxLength(64)]
    public string? TargetEntityId { get; set; }

    [Required]
    public AuditAuthorizationOutcome AuthorizationOutcome { get; set; }

    [MaxLength(2000)]
    public string? Details { get; set; }
}
