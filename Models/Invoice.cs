using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents an itemized customer invoice including service charges and applicable fees (Section 3.4.6, 3.8).
/// </summary>
[Table("Invoices")]
[Index(nameof(InvoiceNumber), IsUnique = true)]
[Index(nameof(Status), nameof(DueDate))]
public class Invoice
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(32)]
    public string InvoiceNumber { get; set; } = string.Empty;

    [Required]
    public int CustomerAccountId { get; set; }

    [ForeignKey(nameof(CustomerAccountId))]
    [InverseProperty(nameof(CustomerAccount.Invoices))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public CustomerAccount CustomerAccount { get; set; } = null!;

    public DateOnly BillingPeriodStart { get; set; }

    public DateOnly BillingPeriodEnd { get; set; }

    [Precision(18, 2)]
    public decimal ServiceSubtotal { get; set; }

    /// <summary>
    /// Automatically appended when the CustomerAccount carries an active CancellationFeeFlag (BR-05, BR-08).
    /// </summary>
    [Precision(18, 2)]
    public decimal CancellationFee { get; set; }

    /// <summary>
    /// Automatically assessed when an invoice passes its due date unpaid (BR-07, FR-06.4).
    /// </summary>
    [Precision(18, 2)]
    public decimal LateFee { get; set; }

    [Precision(18, 2)]
    public decimal TotalDue { get; set; }

    public DateOnly DueDate { get; set; }

    [Required]
    public InvoiceStatus Status { get; set; } = InvoiceStatus.Unpaid;

    public DateTimeOffset IssuedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? PaidAt { get; set; }

    [InverseProperty(nameof(InvoiceLineItem.Invoice))]
    public ICollection<InvoiceLineItem> LineItems { get; set; } = new List<InvoiceLineItem>();

    [InverseProperty(nameof(PaymentRecord.Invoice))]
    public ICollection<PaymentRecord> PaymentRecords { get; set; } = new List<PaymentRecord>();
}
