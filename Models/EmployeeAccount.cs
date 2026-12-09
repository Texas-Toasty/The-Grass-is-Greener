using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents an internal staff account with RBAC role and optional crew assignment (Section 3.4.10, 3.8).
/// </summary>
[Table("EmployeeAccounts")]
[Index(nameof(EmailAddress), IsUnique = true)]
public class EmployeeAccount
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(150)]
    public string FullName { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    [MaxLength(254)]
    public string EmailAddress { get; set; } = string.Empty;

    [Required]
    public EmployeeRole Role { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Crew assignment for Crew Members (Many-to-1 with Crew per Section 3.8).
    /// </summary>
    public int? AssignedCrewId { get; set; }

    [ForeignKey(nameof(AssignedCrewId))]
    [InverseProperty(nameof(Crew.Members))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public Crew? AssignedCrew { get; set; }

    /// <summary>
    /// Crew supervised by this employee when Role is CrewLeader (1-to-1 with Crew per Section 3.8).
    /// </summary>
    [InverseProperty(nameof(Crew.CrewLeader))]
    public Crew? SupervisedCrew { get; set; }

    [MaxLength(100)]
    public string? LocationScope { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? DeactivatedAt { get; set; }

    [InverseProperty(nameof(ServiceAppointment.AssignedCrewMember))]
    public ICollection<ServiceAppointment> AssignedAppointments { get; set; } = new List<ServiceAppointment>();

    [InverseProperty(nameof(QuoteRequest.ReviewedByEmployee))]
    public ICollection<QuoteRequest> ReviewedQuoteRequests { get; set; } = new List<QuoteRequest>();

    [InverseProperty(nameof(CrewReport.SubmittedByEmployee))]
    public ICollection<CrewReport> SubmittedReports { get; set; } = new List<CrewReport>();

    [InverseProperty(nameof(CrewReport.ReviewedByEmployee))]
    public ICollection<CrewReport> ReviewedReports { get; set; } = new List<CrewReport>();

    [InverseProperty(nameof(CrewReport.SubjectEmployee))]
    public ICollection<CrewReport> SubjectPersonnelReports { get; set; } = new List<CrewReport>();

    [InverseProperty(nameof(WeatherAlert.IssuedByEmployee))]
    public ICollection<WeatherAlert> IssuedWeatherAlerts { get; set; } = new List<WeatherAlert>();

    [InverseProperty(nameof(AuditLog.ActorEmployee))]
    public ICollection<AuditLog> AuditLogs { get; set; } = new List<AuditLog>();

    [InverseProperty(nameof(ContactInquiry.HandledByEmployee))]
    public ICollection<ContactInquiry> HandledContactInquiries { get; set; } = new List<ContactInquiry>();
}
