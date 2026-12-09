using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents a weather disruption alert broadcast by an Office Administrator (Section 3.4.8, 3.8, FR-03.6).
/// </summary>
[Table("WeatherAlerts")]
public class WeatherAlert
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int IssuedByEmployeeId { get; set; }

    [ForeignKey(nameof(IssuedByEmployeeId))]
    [InverseProperty(nameof(EmployeeAccount.IssuedWeatherAlerts))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public EmployeeAccount IssuedByEmployee { get; set; } = null!;

    [Required]
    [MaxLength(2000)]
    public string Message { get; set; } = string.Empty;

    public DateOnly AffectedDate { get; set; }

    [MaxLength(100)]
    public string? AffectedZone { get; set; }

    [Required]
    public WeatherAlertRecipientScope RecipientScope { get; set; }

    public DateTimeOffset DispatchedAt { get; set; } = DateTimeOffset.UtcNow;

    [Required]
    public AlertDeliveryStatus DeliveryStatus { get; set; } = AlertDeliveryStatus.Queued;
}
