using System.ComponentModel.DataAnnotations;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>Records a customer follow-up on a quote request (BR-06, UC-03 step 2).</summary>
public class QuoteContactInput
{
    public QuoteContactMethod Method { get; set; } = QuoteContactMethod.Phone;

    [Required(ErrorMessage = "Please describe the conversation or message.")]
    [StringLength(1000, ErrorMessage = "Notes must be 1000 characters or fewer.")]
    public string Notes { get; set; } = string.Empty;
}

/// <summary>Approves a quote request and records the quoted price (FR-03.4, UC-03 step 2).</summary>
public class QuoteApprovalInput
{
    [Required(ErrorMessage = "Please enter the quoted price.")]
    [Range(0.01, 1000000, ErrorMessage = "Quoted price must be greater than zero.")]
    public decimal? QuotedPrice { get; set; }

    [StringLength(2000, ErrorMessage = "Notes must be 2000 characters or fewer.")]
    public string? Notes { get; set; }

    /// <summary>Required for commercial requests: pricing and scheduling approval (FR-02.2).</summary>
    public bool ConfirmCommercialApproval { get; set; }
}

/// <summary>Declines a quote request with a recorded reason.</summary>
public class QuoteDeclineInput
{
    [Required(ErrorMessage = "Please record why the request is being declined.")]
    [StringLength(2000, ErrorMessage = "Reason must be 2000 characters or fewer.")]
    public string Reason { get; set; } = string.Empty;
}
