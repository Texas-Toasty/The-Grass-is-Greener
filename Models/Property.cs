using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents a residential or commercial property within the Fargo-Moorhead service area (Section 3.4.2, 3.8).
/// </summary>
[Table("Properties")]
public class Property
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int CustomerAccountId { get; set; }

    [ForeignKey(nameof(CustomerAccountId))]
    [InverseProperty(nameof(CustomerAccount.Properties))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public CustomerAccount CustomerAccount { get; set; } = null!;

    [Required]
    [MaxLength(200)]
    public string StreetAddress { get; set; } = string.Empty;

    [Required]
    [MaxLength(10)]
    public string ZipCode { get; set; } = string.Empty;

    /// <summary>
    /// Indicates whether the address was verified within the approved Fargo-Moorhead service area (BR-02, SI-02).
    /// </summary>
    public bool ServiceAreaValidated { get; set; }

    [Required]
    public PropertyType PropertyType { get; set; }

    /// <summary>
    /// Property-specific instructions visible to assigned field crews (FR-04.1, FR-02.2).
    /// </summary>
    [MaxLength(1000)]
    public string? SpecialInstructions { get; set; }

    [InverseProperty(nameof(ServiceContract.Property))]
    public ICollection<ServiceContract> ServiceContracts { get; set; } = new List<ServiceContract>();

    [InverseProperty(nameof(ServiceAppointment.Property))]
    public ICollection<ServiceAppointment> Appointments { get; set; } = new List<ServiceAppointment>();
}
