using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents a scheduled service appointment on the Master Schedule and its completion record (Section 3.4.5, 3.8).
/// </summary>
[Table("ServiceAppointments")]
[Index(nameof(ScheduledDate), nameof(AssignedCrewId))]
public class ServiceAppointment
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int ServiceContractId { get; set; }

    [ForeignKey(nameof(ServiceContractId))]
    [InverseProperty(nameof(ServiceContract.Appointments))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public ServiceContract ServiceContract { get; set; } = null!;

    [Required]
    public int PropertyId { get; set; }

    [ForeignKey(nameof(PropertyId))]
    [InverseProperty(nameof(Property.Appointments))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public Property Property { get; set; } = null!;

    public int? AssignedCrewId { get; set; }

    [ForeignKey(nameof(AssignedCrewId))]
    [InverseProperty(nameof(Crew.Appointments))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public Crew? AssignedCrew { get; set; }

    public int? AssignedCrewMemberId { get; set; }

    [ForeignKey(nameof(AssignedCrewMemberId))]
    [InverseProperty(nameof(EmployeeAccount.AssignedAppointments))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public EmployeeAccount? AssignedCrewMember { get; set; }

    /// <summary>
    /// Routine appointments must fall Monday-Thursday during business hours; Friday is reserved
    /// exclusively for weather-delayed rescheduling (BR-04, FR-03.2, FR-03.3).
    /// </summary>
    public DateOnly ScheduledDate { get; set; }

    public TimeOnly WindowStart { get; set; }

    public TimeOnly WindowEnd { get; set; }

    /// <summary>
    /// True when moved to the Friday weather buffer day due to weather disruption (FR-03.3, Section 3.4.5).
    /// </summary>
    public bool WeatherBufferFlag { get; set; }

    [MaxLength(500)]
    public string? WeatherDelayReason { get; set; }

    [Required]
    public AppointmentStatus Status { get; set; } = AppointmentStatus.Scheduled;

    /// <summary>
    /// Automatically recorded when a job is marked Completed (BR-09, FR-04.3).
    /// </summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>
    /// Field completion notes recorded by the Crew Member (BR-09, FR-04.2).
    /// </summary>
    [MaxLength(2000)]
    public string? CrewNotes { get; set; }

    public DateTimeOffset? CancelledAt { get; set; }

    public bool TriggeredCancellationFee { get; set; }

    [InverseProperty(nameof(CrewReport.ServiceAppointment))]
    public ICollection<CrewReport> RelatedReports { get; set; } = new List<CrewReport>();

    [InverseProperty(nameof(InvoiceLineItem.ServiceAppointment))]
    public ICollection<InvoiceLineItem> InvoiceLineItems { get; set; } = new List<InvoiceLineItem>();
}
