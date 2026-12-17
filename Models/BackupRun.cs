using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace TheGrassIsGreener.Models;

/// <summary>
/// Outcome of one scheduled database backup, reported by the backup job (NFR-03, FR-08.4).
/// </summary>
[Table("BackupRuns")]
[Index(nameof(CompletedAt))]
public class BackupRun
{
    [Key]
    public int Id { get; set; }

    public DateTimeOffset CompletedAt { get; set; } = DateTimeOffset.UtcNow;

    public bool Succeeded { get; set; }

    [MaxLength(1000)]
    public string? Details { get; set; }
}
