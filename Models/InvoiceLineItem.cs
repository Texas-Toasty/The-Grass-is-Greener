using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents an individual line item on an itemized customer invoice (FR-06.1, Section 3.4.6).
/// </summary>
[Table("InvoiceLineItems")]
// An appointment can be billed on at most one invoice line (EF leaves NULL rows out of the unique index).
[Index(nameof(ServiceAppointmentId), IsUnique = true)]
public class InvoiceLineItem
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int InvoiceId { get; set; }

    [ForeignKey(nameof(InvoiceId))]
    [InverseProperty(nameof(Invoice.LineItems))]
    [DeleteBehavior(DeleteBehavior.Cascade)]
    public Invoice Invoice { get; set; } = null!;

    public int? ServiceContractId { get; set; }

    [ForeignKey(nameof(ServiceContractId))]
    [InverseProperty(nameof(ServiceContract.InvoiceLineItems))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public ServiceContract? ServiceContract { get; set; }

    public int? ServiceAppointmentId { get; set; }

    [ForeignKey(nameof(ServiceAppointmentId))]
    [InverseProperty(nameof(ServiceAppointment.InvoiceLineItems))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public ServiceAppointment? ServiceAppointment { get; set; }

    [Required]
    public InvoiceLineItemType LineItemType { get; set; }

    [Required]
    [MaxLength(250)]
    public string Description { get; set; } = string.Empty;

    public int Quantity { get; set; } = 1;

    [Precision(18, 2)]
    public decimal UnitPrice { get; set; }

    [Precision(18, 2)]
    public decimal LineTotal { get; set; }
}
