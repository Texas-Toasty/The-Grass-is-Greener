using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Represents a payment attempt or confirmed payment recorded against an invoice (Section 3.8, SI-01).
/// </summary>
[Table("PaymentRecords")]
[Index(nameof(IdempotencyKey), IsUnique = true)]
public class PaymentRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int InvoiceId { get; set; }

    [ForeignKey(nameof(InvoiceId))]
    [InverseProperty(nameof(Invoice.PaymentRecords))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public Invoice Invoice { get; set; } = null!;

    public DateTimeOffset PaymentDate { get; set; } = DateTimeOffset.UtcNow;

    [Precision(18, 2)]
    public decimal AmountPaid { get; set; }

    [Required]
    public PaymentGatewayStatus GatewayConfirmationStatus { get; set; } = PaymentGatewayStatus.Pending;

    /// <summary>
    /// External payment gateway transaction identifier; raw card security codes are never stored (SI-01).
    /// </summary>
    [MaxLength(100)]
    public string? GatewayTransactionId { get; set; }

    [MaxLength(500)]
    public string? FailureReason { get; set; }

    /// <summary>
    /// Unique per payment submission. A repeated submission with the same key can never create a second charge
    /// (FR-06 error handling: prevent duplicate charges on accidental double-submission).
    /// </summary>
    [MaxLength(64)]
    public string? IdempotencyKey { get; set; }

    /// <summary>Issued only after the gateway authorizes the payment (UC-05).</summary>
    [MaxLength(40)]
    public string? ReceiptNumber { get; set; }
}
