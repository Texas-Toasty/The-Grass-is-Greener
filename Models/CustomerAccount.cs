using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents an existing residential or commercial customer account (Section 3.4.1, 3.8).
/// </summary>
[Table("CustomerAccounts")]
[Index(nameof(EmailAddress))]
public class CustomerAccount
{
    [Key]
    public int Id { get; set; }

    [Required]
    public CustomerType CustomerType { get; set; }

    [Required]
    [MaxLength(150)]
    public string FullName { get; set; } = string.Empty;

    [Required]
    [Phone]
    [MaxLength(25)]
    public string PhoneNumber { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    [MaxLength(254)]
    public string EmailAddress { get; set; } = string.Empty;

    /// <summary>
    /// External payment gateway billing profile/token reference (SI-01).
    /// Raw payment card security codes are never stored locally.
    /// </summary>
    [MaxLength(200)]
    public string? BillingProfileReference { get; set; }

    [Required]
    public CustomerAccountStatus AccountStatus { get; set; } = CustomerAccountStatus.Active;

    /// <summary>
    /// Set when a customer cancels on the same day or within the last-minute window (BR-05),
    /// billed on the next invoice and cleared upon full payment (BR-08).
    /// </summary>
    public bool CancellationFeeFlag { get; set; }

    /// <summary>
    /// Tracks whether the customer currently carries an overdue invoice balance (BR-07, Section 3.4.1.1).
    /// </summary>
    public bool HasOverdueBalance { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Verifies eligibility to submit anonymous reviews: current or prior client with at least one
    /// completed service or contract (FR-07.1, BR-11).
    /// </summary>
    [NotMapped]
    public bool IsEligibleForReview =>
        AccountStatus is CustomerAccountStatus.Active or CustomerAccountStatus.Prior
        && ServiceContracts.Any(c =>
            c.ContractStatus == ServiceContractStatus.Completed
            || c.Appointments.Any(a => a.Status == AppointmentStatus.Completed));

    [InverseProperty(nameof(Property.CustomerAccount))]
    public ICollection<Property> Properties { get; set; } = new List<Property>();

    [InverseProperty(nameof(ServiceContract.CustomerAccount))]
    public ICollection<ServiceContract> ServiceContracts { get; set; } = new List<ServiceContract>();

    [InverseProperty(nameof(Invoice.CustomerAccount))]
    public ICollection<Invoice> Invoices { get; set; } = new List<Invoice>();
}
