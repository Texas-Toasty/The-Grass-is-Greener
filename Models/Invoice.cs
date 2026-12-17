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

    // ---- Self-contained invoice record: seller/buyer/terms are copied onto the invoice when it is issued so an
    // old invoice never changes if a customer or business address is edited later (5-year retention, Section 5).
    [MaxLength(150)]
    public string SellerName { get; set; } = string.Empty;

    [MaxLength(250)]
    public string SellerAddress { get; set; } = string.Empty;

    [MaxLength(200)]
    public string SellerContact { get; set; } = string.Empty;

    [MaxLength(150)]
    public string BuyerName { get; set; } = string.Empty;

    [MaxLength(254)]
    public string BuyerEmail { get; set; } = string.Empty;

    [MaxLength(25)]
    public string BuyerPhone { get; set; } = string.Empty;

    /// <summary>Human-readable payment terms, e.g. "Due within 30 days; a $15.00 late fee applies after the due date."</summary>
    [MaxLength(300)]
    public string PaymentTerms { get; set; } = string.Empty;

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
