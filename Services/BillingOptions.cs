namespace TheGrassIsGreener.Services;

/// <summary>
/// Billing settings bound from the "Billing" section of appsettings (NFR-06: configurable without code changes).
/// Fee amounts live in <see cref="Models.SystemConfiguration"/>; these are the remaining billing parameters.
/// </summary>
public sealed class BillingOptions
{
    public const string SectionName = "Billing";

    /// <summary>Days from the invoice date until payment is due.</summary>
    public int PaymentTermsDays { get; set; } = 30;

    /// <summary>How often the billing worker checks for invoices to issue and for overdue invoices.</summary>
    public int WorkerIntervalMinutes { get; set; } = 60;
}

/// <summary>
/// Seller details printed on every invoice. Copied onto each invoice when it is issued.
/// </summary>
public sealed class BusinessProfileOptions
{
    public const string SectionName = "Business";

    public string Name { get; set; } = "The Grass is Greener";
    public string Address { get; set; } = "Fargo, ND";
    public string Phone { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;

    public string ContactLine =>
        string.Join(" | ", new[] { Phone, Email }.Where(v => !string.IsNullOrWhiteSpace(v)));
}

/// <summary>
/// Thresholds for the repeated-unauthorized-access alert (Section 3.2.8.5), bound from the "Security" section.
/// </summary>
public sealed class SecurityMonitoringOptions
{
    public const string SectionName = "Security";

    /// <summary>Denied or failed attempts by the same identifier inside the window that raise an alert.</summary>
    public int FailedAccessThreshold { get; set; } = 5;

    public int WindowMinutes { get; set; } = 15;

    /// <summary>Shared secret the backup job sends in the X-Api-Key header when reporting a backup result.</summary>
    public string BackupApiKey { get; set; } = string.Empty;
}
