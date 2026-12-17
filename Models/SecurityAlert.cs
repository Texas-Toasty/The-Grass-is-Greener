using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Alert raised for IT Specialists: repeated unauthorized access attempts or a failed database backup
/// (FR-08.4, Section 3.2.8.5). Open until an IT Specialist acknowledges it.
/// </summary>
[Table("SecurityAlerts")]
[Index(nameof(AcknowledgedAt), nameof(CreatedAt))]
public class SecurityAlert
{
    [Key]
    public int Id { get; set; }

    [Required]
    public SecurityAlertType AlertType { get; set; }

    /// <summary>Who or what the alert is about (an email address for access alerts, "Database backup" for backups).</summary>
    [Required]
    [MaxLength(254)]
    public string Subject { get; set; } = string.Empty;

    [Required]
    [MaxLength(1000)]
    public string Message { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? AcknowledgedAt { get; set; }

    public int? AcknowledgedByEmployeeId { get; set; }

    [ForeignKey(nameof(AcknowledgedByEmployeeId))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public EmployeeAccount? AcknowledgedByEmployee { get; set; }
}
