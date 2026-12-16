using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// A single customer follow-up recorded by an Office Administrator against a quote request (BR-06, FR-03.4, UC-03).
/// </summary>
[Table("QuoteContactLogs")]
[Index(nameof(QuoteRequestId), nameof(ContactedAt))]
public class QuoteContactLog
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int QuoteRequestId { get; set; }

    [ForeignKey(nameof(QuoteRequestId))]
    [InverseProperty(nameof(QuoteRequest.ContactLogs))]
    [DeleteBehavior(DeleteBehavior.Cascade)]
    public QuoteRequest QuoteRequest { get; set; } = null!;

    [Required]
    public int ContactedByEmployeeId { get; set; }

    [ForeignKey(nameof(ContactedByEmployeeId))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public EmployeeAccount ContactedByEmployee { get; set; } = null!;

    public DateTimeOffset ContactedAt { get; set; } = DateTimeOffset.UtcNow;

    [Required]
    public QuoteContactMethod Method { get; set; }

    [Required]
    [MaxLength(1000)]
    public string Notes { get; set; } = string.Empty;
}
