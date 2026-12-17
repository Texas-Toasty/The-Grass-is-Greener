namespace TheGrassIsGreener.Models;

/// <summary>
/// Customer classification (Section 2.3, 3.4.1, 3.8).
/// </summary>
public enum CustomerType
{
    Residential = 0,
    Commercial = 1
}

/// <summary>
/// Customer account lifecycle and billing standing (Section 3.4.1, 4.2.3).
/// </summary>
public enum CustomerAccountStatus
{
    Active = 0,
    Prior = 1,
    ServiceHold = 2
}

/// <summary>
/// Target property classification (Section 3.4.2, 3.4.3).
/// </summary>
public enum PropertyType
{
    Residential = 0,
    Commercial = 1
}

/// <summary>
/// Core service categories offered by The Grass is Greener (Section 3.2.1.2, 3.4.4).
/// </summary>
public enum ServiceCategory
{
    Mowing = 0,
    Landscaping = 1,
    SnowRemoval = 2
}

/// <summary>
/// Contract term classification enforcing seasonal contracts for mowing/snow removal (BR-03, Section 3.4.4).
/// </summary>
public enum ContractTermType
{
    SeasonalRecurring = 0,
    LandscapingProjectScope = 1
}

/// <summary>
/// Lifecycle status of a service contract (Section 3.4.4).
/// </summary>
public enum ServiceContractStatus
{
    PendingApproval = 0,
    Active = 1,
    OnHold = 2,
    Cancelled = 3,
    Completed = 4
}

/// <summary>
/// Same-day business-hour response SLA tracking status (BR-06, Section 3.4.3, 3.8).
/// </summary>
public enum QuoteSlaStatus
{
    NotApplicable = 0,
    PendingSameDay = 1,
    Met = 2,
    Missed = 3
}

/// <summary>
/// Quote request review and approval lifecycle (Section 3.4.3, 4.2.1).
/// </summary>
public enum QuoteReviewStatus
{
    Submitted = 0,
    RejectedValidation = 1,
    PendingOfficeReview = 2,
    CustomerContacted = 3,
    Approved = 4,
    Declined = 5
}

/// <summary>
/// Service appointment lifecycle on the Master Schedule (Section 3.4.5, 4.2.2).
/// </summary>
public enum AppointmentStatus
{
    Scheduled = 0,
    InProgress = 1,
    Completed = 2,
    Delayed = 3,
    RescheduledFridayBuffer = 4,
    SuspendedServiceHold = 5,
    Cancelled = 6
}

/// <summary>
/// Invoice payment status (Section 3.4.6, 3.8).
/// </summary>
public enum InvoiceStatus
{
    Unpaid = 0,
    Paid = 1,
    Overdue = 2
}

/// <summary>
/// Itemized line item categories on a customer invoice (FR-06.1, FR-06.2, FR-06.4).
/// </summary>
public enum InvoiceLineItemType
{
    ServiceCharge = 0,
    CancellationFee = 1,
    LateFee = 2,
    Adjustment = 3
}

/// <summary>
/// External payment gateway transaction confirmation status (SI-01, Section 3.8).
/// </summary>
public enum PaymentGatewayStatus
{
    Pending = 0,
    Authorized = 1,
    Declined = 2,
    Refunded = 3
}

/// <summary>
/// Categories for crew field reports and schedule concerns (FR-05.4, Section 3.4.7, 3.8).
/// </summary>
public enum CrewReportCategory
{
    EquipmentIssue = 0,
    PropertyDamage = 1,
    SafetyConcern = 2,
    CrewMemberReport = 3,
    ScheduleEditSuggestion = 4
}

/// <summary>
/// Office Administrator review status for crew reports and schedule concerns (FR-03.5, Section 3.4.7).
/// </summary>
public enum ReportReviewStatus
{
    Pending = 0,
    UnderReview = 1,
    Approved = 2,
    Declined = 3,
    Resolved = 4
}

/// <summary>
/// Target recipient scope for weather disruption alerts (FR-03.6, Section 3.4.8).
/// </summary>
public enum WeatherAlertRecipientScope
{
    AffectedCustomers = 0,
    AffectedCrews = 1,
    BothCustomersAndCrews = 2
}

/// <summary>
/// Notification gateway delivery status for weather alerts (SI-03, Section 3.4.8).
/// </summary>
public enum AlertDeliveryStatus
{
    Queued = 0,
    Sent = 1,
    PartiallyFailed = 2,
    Failed = 3
}

/// <summary>
/// Internal employee RBAC roles (FR-08.1, Section 3.4.10).
/// </summary>
public enum EmployeeRole
{
    OfficeAdministrator = 0,
    CrewLeader = 1,
    CrewMember = 2,
    ItSpecialist = 3
}

/// <summary>
/// Authorization and security event outcome recorded in AuditLog (FR-08.3, Section 3.4.10, 3.8).
/// </summary>
public enum AuditAuthorizationOutcome
{
    Succeeded = 0,
    Denied = 1,
    FailedAuthentication = 2,
    SystemEvent = 3
}

/// <summary>
/// Handling status for Contact Us inquiries (FR-01.6).
/// </summary>
public enum ContactInquiryStatus
{
    New = 0,
    InProgress = 1,
    Resolved = 2
}

/// <summary>
/// How an Office Administrator contacted a quote requester (FR-03.4, UC-03, BR-06).
/// </summary>
public enum QuoteContactMethod
{
    Phone = 0,
    Email = 1,
    TextMessage = 2,
    Other = 3
}

/// <summary>
/// Who a recorded notification was addressed to (SI-03).
/// </summary>
public enum NotificationRecipientKind
{
    Customer = 0,
    Employee = 1
}

/// <summary>
/// Delivery outcome of one notification handed to the notification service (SI-03, NFR-02).
/// </summary>
public enum NotificationDispatchStatus
{
    Queued = 0,
    Sent = 1,
    Failed = 2
}

/// <summary>
/// Kinds of security / operations alert raised for IT Specialists (FR-08.4, Section 3.2.8.5).
/// </summary>
public enum SecurityAlertType
{
    RepeatedUnauthorizedAccess = 0,
    BackupFailure = 1
}

/// <summary>
/// Technical support ticket lifecycle tracked by IT Specialists (FR-08.4).
/// </summary>
public enum TechnicalTicketStatus
{
    Open = 0,
    InProgress = 1,
    Resolved = 2
}
