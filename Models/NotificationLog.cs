using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// One message handed to the notification service (SI-03), with its delivery outcome. Gives staff a
/// per-recipient delivery status for weather alerts (FR-03.6) and lets employees see decisions
/// communicated to them (FR-03.5).
/// </summary>
[Table("NotificationLogs")]
[Index(nameof(WeatherAlertId))]
[Index(nameof(RecipientEmail), nameof(CreatedAt))]
public class NotificationLog
{
    [Key]
    public long Id { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [Required]
    public NotificationRecipientKind RecipientKind { get; set; }

    [Required]
    [MaxLength(150)]
    public string RecipientName { get; set; } = string.Empty;

    [Required]
    [MaxLength(254)]
    public string RecipientEmail { get; set; } = string.Empty;

    [Required]
    [MaxLength(200)]
    public string Subject { get; set; } = string.Empty;

    [Required]
    [MaxLength(4000)]
    public string Body { get; set; } = string.Empty;

    [Required]
    public NotificationDispatchStatus Status { get; set; } = NotificationDispatchStatus.Queued;

    [MaxLength(500)]
    public string? FailureReason { get; set; }

    /// <summary>Set when the message was sent as part of a weather alert broadcast.</summary>
    public int? WeatherAlertId { get; set; }

    [ForeignKey(nameof(WeatherAlertId))]
    [DeleteBehavior(DeleteBehavior.SetNull)]
    public WeatherAlert? WeatherAlert { get; set; }
}
