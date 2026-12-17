using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Technical support ticket tracked by IT Specialists (FR-08.4). Tickets never carry business approvals.
/// </summary>
[Table("TechnicalTickets")]
[Index(nameof(Status), nameof(CreatedAt))]
public class TechnicalTicket
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(150)]
    public string Title { get; set; } = string.Empty;

    [Required]
    [MaxLength(2000)]
    public string Description { get; set; } = string.Empty;

    [Required]
    public TechnicalTicketStatus Status { get; set; } = TechnicalTicketStatus.Open;

    public int CreatedByEmployeeId { get; set; }

    [ForeignKey(nameof(CreatedByEmployeeId))]
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public EmployeeAccount CreatedByEmployee { get; set; } = null!;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? ResolvedAt { get; set; }
}
