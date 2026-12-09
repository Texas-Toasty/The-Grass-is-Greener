using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents an operational field crew supervised by a Crew Leader (Section 3.8).
/// </summary>
[Table("Crews")]
[Index(nameof(CrewLeaderId), IsUnique = true)]
public class Crew
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string LocationZone { get; set; } = string.Empty;

    /// <summary>
    /// 1-to-1 supervising Crew Leader reference (Section 3.8).
    /// </summary>
    public int? CrewLeaderId { get; set; }

    [ForeignKey(nameof(CrewLeaderId))]
    [InverseProperty(nameof(EmployeeAccount.SupervisedCrew))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public EmployeeAccount? CrewLeader { get; set; }

    [InverseProperty(nameof(EmployeeAccount.AssignedCrew))]
    public ICollection<EmployeeAccount> Members { get; set; } = new List<EmployeeAccount>();

    [InverseProperty(nameof(ServiceAppointment.AssignedCrew))]
    public ICollection<ServiceAppointment> Appointments { get; set; } = new List<ServiceAppointment>();
}
