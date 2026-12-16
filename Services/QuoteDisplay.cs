using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>Shared labels and badges for quote review screens.</summary>
public static class QuoteDisplay
{
    public static string ServiceLabel(ServiceCategory category) => category switch
    {
        ServiceCategory.SnowRemoval => "Snow Removal",
        _ => category.ToString()
    };

    public static string ContactMethodLabel(QuoteContactMethod method) => method switch
    {
        QuoteContactMethod.TextMessage => "Text message",
        QuoteContactMethod.Phone => "Phone call",
        _ => method.ToString()
    };

    public static string StatusLabel(QuoteReviewStatus status, bool hasContract) => status switch
    {
        QuoteReviewStatus.PendingOfficeReview => "Pending review",
        QuoteReviewStatus.CustomerContacted => "Contacted - awaiting decision",
        QuoteReviewStatus.Approved when hasContract => "Converted to contract",
        QuoteReviewStatus.Approved => "Approved - awaiting customer",
        QuoteReviewStatus.Declined => "Declined",
        QuoteReviewStatus.RejectedValidation => "Rejected (validation)",
        _ => "Submitted"
    };

    public static string StatusCss(QuoteReviewStatus status, bool hasContract) => status switch
    {
        QuoteReviewStatus.PendingOfficeReview => "text-bg-primary",
        QuoteReviewStatus.CustomerContacted => "text-bg-info",
        QuoteReviewStatus.Approved when hasContract => "text-bg-success",
        QuoteReviewStatus.Approved => "text-bg-success",
        QuoteReviewStatus.Declined => "text-bg-secondary",
        _ => "text-bg-light"
    };

    /// <summary>Badge describing the same-business-day response deadline (BR-06, FR-03.4).</summary>
    public static (string Text, string Css) SlaBadge(
        QuoteSlaStatus sla, DateTimeOffset? deadline, DateTimeOffset now)
    {
        switch (sla)
        {
            case QuoteSlaStatus.PendingSameDay when deadline is { } d:
                return now > d
                    ? ($"Overdue - was due {BusinessTime.FormatTime(d)}", "text-bg-danger")
                    : ($"Respond by {BusinessTime.FormatTime(d)}", "text-bg-warning");
            case QuoteSlaStatus.Met:
                return ("Same-day response met", "text-bg-success");
            case QuoteSlaStatus.Missed:
                return ("Same-day deadline missed", "text-bg-danger");
            default:
                return ("After hours - next business day", "text-bg-light border");
        }
    }
}
