using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents a field report (equipment, damage, safety, personnel) or Master Schedule change suggestion
/// submitted by crew personnel for Office Administrator review (Section 3.4.7, 3.8, BR-14).
/// </summary>
[Table("CrewReports")]
public class CrewReport
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int SubmittedByEmployeeId { get; set; }

    [ForeignKey(nameof(SubmittedByEmployeeId))]
    [InverseProperty(nameof(EmployeeAccount.SubmittedReports))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public EmployeeAccount SubmittedByEmployee { get; set; } = null!;

    public int? ReviewedByEmployeeId { get; set; }

    [ForeignKey(nameof(ReviewedByEmployeeId))]
    [InverseProperty(nameof(EmployeeAccount.ReviewedReports))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public EmployeeAccount? ReviewedByEmployee { get; set; }

    /// <summary>
    /// Optional reference to the appointment associated with a schedule edit suggestion or field incident.
    /// </summary>
    public int? ServiceAppointmentId { get; set; }

    [ForeignKey(nameof(ServiceAppointmentId))]
    [InverseProperty(nameof(ServiceAppointment.RelatedReports))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public ServiceAppointment? ServiceAppointment { get; set; }

    /// <summary>
    /// Optional reference to a crew member when Category is <see cref="CrewReportCategory.CrewMemberReport"/> (FR-05.4).
    /// </summary>
    public int? SubjectEmployeeId { get; set; }

    [ForeignKey(nameof(SubjectEmployeeId))]
    [InverseProperty(nameof(EmployeeAccount.SubjectPersonnelReports))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public EmployeeAccount? SubjectEmployee { get; set; }

    [Required]
    public CrewReportCategory Category { get; set; }

    [Required]
    [MaxLength(2000)]
    public string Details { get; set; } = string.Empty;

    public DateTimeOffset SubmittedAt { get; set; } = DateTimeOffset.UtcNow;

    [Required]
    public ReportReviewStatus ReviewStatus { get; set; } = ReportReviewStatus.Pending;

    public DateOnly? ProposedScheduledDate { get; set; }

    [MaxLength(1000)]
    public string? ReviewNotes { get; set; }

    public DateTimeOffset? ReviewedAt { get; set; }
}
