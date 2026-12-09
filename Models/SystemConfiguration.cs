using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Configurable operational parameters decoupled from source code (Section 2.5, NFR-06, Prices and Fees).
/// </summary>
[Table("SystemConfigurations")]
public class SystemConfiguration
{
    [Key]
    public int Id { get; set; }

    /// <summary>
    /// Standard business-hour start time (Monday-Thursday routine scheduling, BR-04, NFR-04).
    /// </summary>
    public TimeOnly BusinessHoursStart { get; set; } = new(7, 0);

    /// <summary>
    /// Standard business-hour end time (BR-04, NFR-04).
    /// </summary>
    public TimeOnly BusinessHoursEnd { get; set; } = new(18, 0);

    /// <summary>
    /// Threshold in hours before a scheduled appointment where cancellation incurs a fee (BR-05, NFR-06).
    /// </summary>
    public int LastMinuteCancellationCutoffHours { get; set; } = 24;

    [Precision(18, 2)]
    public decimal CancellationFeeAmount { get; set; }

    [Precision(18, 2)]
    public decimal LateFeeAmount { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
