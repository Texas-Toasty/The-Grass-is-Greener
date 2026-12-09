using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents a recurring seasonal contract (mowing/snow removal) or approved landscaping project (Section 3.4.4, 3.8).
/// </summary>
[Table("ServiceContracts")]
[Index(nameof(QuoteRequestId), IsUnique = true)]
public class ServiceContract
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int CustomerAccountId { get; set; }

    [ForeignKey(nameof(CustomerAccountId))]
    [InverseProperty(nameof(CustomerAccount.ServiceContracts))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public CustomerAccount CustomerAccount { get; set; } = null!;

    [Required]
    public int PropertyId { get; set; }

    [ForeignKey(nameof(PropertyId))]
    [InverseProperty(nameof(Property.ServiceContracts))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public Property Property { get; set; } = null!;

    /// <summary>
    /// Optional originating quote request (1-to-1 conversion per Section 3.8).
    /// </summary>
    public int? QuoteRequestId { get; set; }

    [ForeignKey(nameof(QuoteRequestId))]
    [InverseProperty(nameof(QuoteRequest.ConvertedServiceContract))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public QuoteRequest? OriginatingQuoteRequest { get; set; }

    [Required]
    public ServiceCategory ServiceCategory { get; set; }

    /// <summary>
    /// Mowing and snow removal must use <see cref="ContractTermType.SeasonalRecurring"/> (BR-03).
    /// </summary>
    [Required]
    public ContractTermType SeasonalTerm { get; set; }

    [MaxLength(100)]
    public string? TermDescription { get; set; }

    [Precision(18, 2)]
    public decimal ApprovedPricing { get; set; }

    [Required]
    public ServiceContractStatus ContractStatus { get; set; } = ServiceContractStatus.PendingApproval;

    public DateOnly? StartDate { get; set; }

    public DateOnly? EndDate { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [InverseProperty(nameof(ServiceAppointment.ServiceContract))]
    public ICollection<ServiceAppointment> Appointments { get; set; } = new List<ServiceAppointment>();

    [InverseProperty(nameof(InvoiceLineItem.ServiceContract))]
    public ICollection<InvoiceLineItem> InvoiceLineItems { get; set; } = new List<InvoiceLineItem>();
}
