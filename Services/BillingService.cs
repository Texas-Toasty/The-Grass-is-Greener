using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>A paid invoice together with the payment that settled it (UC-05 receipt).</summary>
public sealed record InvoiceReceipt(Invoice Invoice, PaymentRecord Payment);

/// <summary>
/// Invoicing, payment, late fees and Service Holds (FR-06.1 to FR-06.6, UC-05, BR-05, BR-07, BR-08, BR-10).
///
/// Invoices are issued by a billing run for completed work (per-visit mowing/snow removal, per-project landscaping)
/// plus any cancellation fee flagged on the account. Each invoice copies the seller and buyer details so it stays a
/// complete record of the contracted services it billed. Customers only ever see their own invoices; Office
/// Administrators get read-only lookup; IT Specialists and crews have no invoice access (FR-08.2).
/// </summary>
public class BillingService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider,
    INotificationService notifications,
    IPaymentGateway gateway,
    IOptions<BillingOptions> billingOptions,
    IOptions<BusinessProfileOptions> businessOptions,
    ILogger<BillingService> logger)
{
    private static readonly EmployeeRole[] OfficeAdminOnly = [EmployeeRole.OfficeAdministrator];
    private readonly BillingOptions billing = billingOptions.Value;
    private readonly BusinessProfileOptions business = businessOptions.Value;

    // ------------------------------------------------------------------------------------------------------
    // Customer view (FR-06.6, FR-02.1, BR-10)
    // ------------------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<Invoice>> GetInvoicesForCustomerAsync(int customerId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Invoices
            .AsNoTracking()
            .Where(i => i.CustomerAccountId == customerId)
            .OrderByDescending(i => i.IssuedAt)
            .ToListAsync(ct);
    }

    public async Task<CustomerOperationResult<Invoice>> GetCustomerInvoiceAsync(
        int customerId, int invoiceId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var invoice = await db.Invoices
            .AsNoTracking()
            .Include(i => i.CustomerAccount)
            .Include(i => i.LineItems)
            .Include(i => i.PaymentRecords)
            .FirstOrDefaultAsync(i => i.Id == invoiceId, ct);

        if (invoice is null)
            return CustomerOperationResult<Invoice>.NotFound("Invoice could not be found.");

        if (invoice.CustomerAccountId != customerId)
        {
            await LogDeniedAccessAsync(db, customerId, "UnauthorizedInvoiceReadAttempt", invoiceId, ct);
            return CustomerOperationResult<Invoice>.Forbidden();
        }

        invoice.LineItems = invoice.LineItems.OrderBy(l => l.Id).ToList();
        return CustomerOperationResult<Invoice>.OkData(invoice);
    }

    public async Task<CustomerOperationResult<InvoiceReceipt>> GetReceiptAsync(
        int customerId, int invoiceId, CancellationToken ct = default)
    {
        var result = await GetCustomerInvoiceAsync(customerId, invoiceId, ct);
        if (!result.Success || result.Data is null)
        {
            return new CustomerOperationResult<InvoiceReceipt>
            {
                Success = false,
                IsForbidden = result.IsForbidden,
                IsNotFound = result.IsNotFound,
                Message = result.Message
            };
        }

        var payment = result.Data.PaymentRecords
            .Where(p => p.GatewayConfirmationStatus == PaymentGatewayStatus.Authorized)
            .OrderByDescending(p => p.PaymentDate)
            .FirstOrDefault();

        return payment is null
            ? CustomerOperationResult<InvoiceReceipt>.NotFound("No payment receipt exists for this invoice yet.")
            : CustomerOperationResult<InvoiceReceipt>.OkData(new InvoiceReceipt(result.Data, payment));
    }

    // ------------------------------------------------------------------------------------------------------
    // Office Administrator read-only lookup (FR-06.6, UI-02)
    // ------------------------------------------------------------------------------------------------------

    public async Task<StaffOperationResult<IReadOnlyList<Invoice>>> SearchInvoicesForOfficeAsync(
        int employeeId, string? searchTerm, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var admin = await StaffAccess.RequireRoleAsync(
            db, timeProvider, employeeId, OfficeAdminOnly, "Invoice.LookupDenied", nameof(Invoice), null, ct);
        if (admin is null)
            return StaffOperationResult<IReadOnlyList<Invoice>>.FromFailure(StaffOperationResult.Forbidden());

        var query = db.Invoices.AsNoTracking().Include(i => i.CustomerAccount).AsQueryable();
        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim();
            query = query.Where(i =>
                i.InvoiceNumber.Contains(term)
                || i.BuyerName.Contains(term)
                || i.CustomerAccount.FullName.Contains(term)
                || i.CustomerAccount.EmailAddress.Contains(term));
        }

        var invoices = await query.OrderByDescending(i => i.IssuedAt).Take(200).ToListAsync(ct);
        return StaffOperationResult<IReadOnlyList<Invoice>>.WithData(invoices);
    }

    public async Task<StaffOperationResult<Invoice>> GetInvoiceForOfficeAsync(
        int employeeId, int invoiceId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var admin = await StaffAccess.RequireRoleAsync(
            db, timeProvider, employeeId, OfficeAdminOnly, "Invoice.ViewDenied", nameof(Invoice),
            invoiceId.ToString(), ct);
        if (admin is null)
            return StaffOperationResult<Invoice>.FromFailure(StaffOperationResult.Forbidden());

        var invoice = await db.Invoices
            .AsNoTracking()
            .Include(i => i.CustomerAccount)
            .Include(i => i.LineItems)
            .Include(i => i.PaymentRecords)
            .FirstOrDefaultAsync(i => i.Id == invoiceId, ct);

        if (invoice is null)
            return StaffOperationResult<Invoice>.FromFailure(StaffOperationResult.NotFound("Invoice could not be found."));

        invoice.LineItems = invoice.LineItems.OrderBy(l => l.Id).ToList();
        return StaffOperationResult<Invoice>.WithData(invoice);
    }

    // ------------------------------------------------------------------------------------------------------
    // Invoice generation (FR-06.1, FR-06.2)
    // ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Monthly billing run: bills everything completed up to the end of last month. Safe to run repeatedly -
    /// an appointment can only be billed once, and a cancellation fee is not added while an earlier invoice
    /// still carries it.
    /// </summary>
    public async Task<int> GenerateMonthlyInvoicesAsync(CancellationToken ct = default)
    {
        var today = TodayCentral();
        var firstOfThisMonth = new DateOnly(today.Year, today.Month, 1);
        return await GenerateInvoicesThroughAsync(firstOfThisMonth.AddDays(-1), ct);
    }

    /// <summary>Bills all completed, not-yet-billed work through <paramref name="periodEnd"/> for every account.</summary>
    public async Task<int> GenerateInvoicesThroughAsync(DateOnly periodEnd, CancellationToken ct = default)
    {
        List<int> accountIds;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            accountIds = await db.CustomerAccounts.AsNoTracking().Select(a => a.Id).ToListAsync(ct);
        }

        var created = 0;
        foreach (var accountId in accountIds)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (await GenerateInvoiceForAccountAsync(accountId, periodEnd, ct) is not null)
                    created++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One bad account must not stop everyone else's invoices.
                logger.LogError(ex, "Invoice generation failed for customer account {AccountId}", accountId);
            }
        }

        return created;
    }

    /// <summary>
    /// Builds one itemized invoice for an account, or returns null when there is nothing to bill.
    /// </summary>
    public async Task<Invoice?> GenerateInvoiceForAccountAsync(
        int accountId, DateOnly periodEnd, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var account = await db.CustomerAccounts.FirstOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null)
            return null;

        var config = await db.SystemConfigurations.AsNoTracking().OrderBy(c => c.Id).FirstOrDefaultAsync(ct)
                     ?? new SystemConfiguration();

        var now = timeProvider.GetUtcNow();
        var periodEndExclusive = StartOfDayCentral(periodEnd.AddDays(1));
        var lines = new List<InvoiceLineItem>();
        var billedDates = new List<DateOnly>();

        // Per-visit services (mowing, snow removal): one line per completed appointment not yet billed.
        var visits = await db.ServiceAppointments
            .Include(a => a.ServiceContract)
            .Include(a => a.Property)
            .Where(a => a.ServiceContract.CustomerAccountId == accountId
                        && a.ServiceContract.SeasonalTerm == ContractTermType.SeasonalRecurring
                        && a.Status == AppointmentStatus.Completed
                        && a.CompletedAt != null
                        && a.CompletedAt < periodEndExclusive
                        && !a.InvoiceLineItems.Any())
            .OrderBy(a => a.CompletedAt)
            .ToListAsync(ct);

        foreach (var visit in visits)
        {
            var completedOn = DateOnly.FromDateTime(BusinessTime.ToCentral(visit.CompletedAt!.Value).DateTime);
            billedDates.Add(completedOn);
            var rate = visit.ServiceContract.ApprovedPricing;
            lines.Add(new InvoiceLineItem
            {
                ServiceContractId = visit.ServiceContractId,
                ServiceAppointmentId = visit.Id,
                LineItemType = InvoiceLineItemType.ServiceCharge,
                Description = Truncate(
                    $"{CategoryLabel(visit.ServiceContract.ServiceCategory)} visit - {visit.Property.StreetAddress} - " +
                    $"completed {completedOn:MMM d, yyyy} (Contract #{visit.ServiceContractId})", 250),
                Quantity = 1,
                UnitPrice = rate,
                LineTotal = rate
            });
        }

        // Landscaping projects: billed once, after the project is complete.
        var projects = await db.ServiceContracts
            .Include(c => c.Property)
            .Include(c => c.Appointments)
            .Where(c => c.CustomerAccountId == accountId
                        && c.SeasonalTerm == ContractTermType.LandscapingProjectScope
                        && c.ContractStatus != ServiceContractStatus.Cancelled
                        && c.ContractStatus != ServiceContractStatus.PendingApproval
                        && !c.InvoiceLineItems.Any())
            .ToListAsync(ct);

        foreach (var project in projects.Where(p => IsProjectComplete(p, periodEndExclusive)))
        {
            lines.Add(new InvoiceLineItem
            {
                ServiceContractId = project.Id,
                LineItemType = InvoiceLineItemType.ServiceCharge,
                Description = Truncate(
                    $"{CategoryLabel(project.ServiceCategory)} project - {project.Property.StreetAddress} " +
                    $"(Contract #{project.Id})", 250),
                Quantity = 1,
                UnitPrice = project.ApprovedPricing,
                LineTotal = project.ApprovedPricing
            });
        }

        // FR-06.2 / BR-08: an active cancellation fee flag adds the fee to the next generated invoice.
        // Not repeated while an earlier unpaid invoice already carries it.
        var cancellationFee = 0m;
        if (account.CancellationFeeFlag && config.CancellationFeeAmount > 0)
        {
            var alreadyOnOpenInvoice = await db.Invoices.AnyAsync(
                i => i.CustomerAccountId == accountId && i.CancellationFee > 0 && i.Status != InvoiceStatus.Paid, ct);
            if (!alreadyOnOpenInvoice)
            {
                cancellationFee = config.CancellationFeeAmount;
                lines.Add(new InvoiceLineItem
                {
                    LineItemType = InvoiceLineItemType.CancellationFee,
                    Description = "Same-day / last-minute cancellation fee",
                    Quantity = 1,
                    UnitPrice = cancellationFee,
                    LineTotal = cancellationFee
                });
            }
        }

        if (lines.Count == 0)
            return null;

        var serviceSubtotal = lines
            .Where(l => l.LineItemType == InvoiceLineItemType.ServiceCharge)
            .Sum(l => l.LineTotal);
        var dueDate = TodayCentral().AddDays(billing.PaymentTermsDays);
        var periodStart = billedDates.Count > 0 ? billedDates.Min() : new DateOnly(periodEnd.Year, periodEnd.Month, 1);

        var invoice = new Invoice
        {
            InvoiceNumber = await GenerateInvoiceNumberAsync(db, periodEnd, ct),
            CustomerAccountId = accountId,
            BillingPeriodStart = periodStart,
            BillingPeriodEnd = periodEnd,
            ServiceSubtotal = serviceSubtotal,
            CancellationFee = cancellationFee,
            LateFee = 0m,
            TotalDue = serviceSubtotal + cancellationFee,
            DueDate = dueDate,
            Status = InvoiceStatus.Unpaid,
            IssuedAt = now,
            SellerName = Truncate(business.Name, 150),
            SellerAddress = Truncate(business.Address, 250),
            SellerContact = Truncate(business.ContactLine, 200),
            BuyerName = Truncate(account.FullName, 150),
            BuyerEmail = Truncate(account.EmailAddress, 254),
            BuyerPhone = Truncate(account.PhoneNumber, 25),
            PaymentTerms = Truncate(
                $"Payment is due within {billing.PaymentTermsDays} days of the invoice date ({dueDate:MMM d, yyyy}). " +
                $"A late fee of {config.LateFeeAmount:C} is added to invoices unpaid after the due date, and scheduled " +
                "services are placed on hold until the balance is paid in full.", 300),
            LineItems = lines
        };

        db.Invoices.Add(invoice);
        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = now,
            ActorRole = "System",
            ActorIdentifier = "BillingService",
            ActionPerformed = "Invoice.Generated",
            TargetEntity = nameof(Invoice),
            TargetEntityId = invoice.InvoiceNumber,
            AuthorizationOutcome = AuditAuthorizationOutcome.SystemEvent,
            Details = $"Invoice for customer #{accountId}: {lines.Count} line(s), total {invoice.TotalDue:C}, due {dueDate:yyyy-MM-dd}."
        });

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Another run billed the same appointment first (unique index on InvoiceLineItems.ServiceAppointmentId).
            logger.LogWarning(ex, "Invoice for customer {AccountId} was not saved; likely already billed.", accountId);
            return null;
        }

        await TrySendAsync(
            [new NotificationMessage(
                NotificationRecipientKind.Customer, account.FullName, account.EmailAddress,
                $"New invoice {invoice.InvoiceNumber}",
                $"Your invoice {invoice.InvoiceNumber} for {invoice.TotalDue:C} is ready and due {dueDate:MMM d, yyyy}. " +
                "Sign in to view and pay it.")],
            ct);

        return invoice;
    }

    // ------------------------------------------------------------------------------------------------------
    // Payment (FR-06.5/06.6, UC-05, SI-01)
    // ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Pays an invoice in full through the gateway. <paramref name="idempotencyKey"/> is created once per payment form;
    /// repeating the same submission can never charge twice. Failures leave the invoice unpaid.
    /// </summary>
    public async Task<CustomerOperationResult> PayInvoiceAsync(
        int customerId, int invoiceId, string? paymentMethodToken, string? idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 64)
        {
            return Failure("This payment form has expired. Please reload the page and try again.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var invoice = await db.Invoices
            .Include(i => i.CustomerAccount)
            .Include(i => i.PaymentRecords)
            .FirstOrDefaultAsync(i => i.Id == invoiceId, ct);

        if (invoice is null)
            return CustomerOperationResult.NotFound("Invoice could not be found.");

        // BR-10: customers can only pay their own invoices.
        if (invoice.CustomerAccountId != customerId)
        {
            await LogDeniedAccessAsync(db, customerId, "UnauthorizedInvoicePaymentAttempt", invoiceId, ct);
            return CustomerOperationResult.Forbidden();
        }

        // The same submission arriving again (double-click, refresh, retry) never reaches the gateway twice.
        var earlier = invoice.PaymentRecords.FirstOrDefault(p => p.IdempotencyKey == idempotencyKey);
        if (earlier is not null)
            return DescribeEarlierAttempt(earlier);

        if (invoice.Status == InvoiceStatus.Paid)
            return Failure("This invoice has already been paid. You were not charged again.");

        var now = timeProvider.GetUtcNow();

        // A payment that never got an answer (e.g. the server restarted mid-request) must not block the invoice forever.
        var stale = invoice.PaymentRecords
            .Where(p => p.GatewayConfirmationStatus == PaymentGatewayStatus.Pending && p.PaymentDate < now.AddMinutes(-10))
            .ToList();
        foreach (var old in stale)
        {
            old.GatewayConfirmationStatus = PaymentGatewayStatus.Declined;
            old.FailureReason = "Timed out before the payment processor responded.";
        }

        if (stale.Count > 0)
            await db.SaveChangesAsync(ct);

        var amount = invoice.TotalDue;
        var payment = new PaymentRecord
        {
            InvoiceId = invoice.Id,
            PaymentDate = now,
            AmountPaid = amount,
            GatewayConfirmationStatus = PaymentGatewayStatus.Pending,
            IdempotencyKey = idempotencyKey
        };
        db.PaymentRecords.Add(payment);

        try
        {
            // The unique indexes allow only one pending payment per invoice and one use per key.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Failure("A payment for this invoice is already being processed. Please wait a moment and refresh the page.");
        }

        // We now hold the invoice's only pending slot, so any authorized payment visible here is final.
        var alreadyPaid = await db.PaymentRecords.AnyAsync(
            p => p.InvoiceId == invoice.Id && p.Id != payment.Id
                 && p.GatewayConfirmationStatus == PaymentGatewayStatus.Authorized, ct);
        if (alreadyPaid)
        {
            payment.GatewayConfirmationStatus = PaymentGatewayStatus.Declined;
            payment.FailureReason = "Invoice was already paid.";
            await db.SaveChangesAsync(CancellationToken.None);
            return Failure("This invoice has already been paid. You were not charged again.");
        }

        PaymentGatewayResult answer;
        try
        {
            answer = await gateway.AuthorizeAsync(
                new PaymentGatewayRequest(amount, paymentMethodToken ?? string.Empty, idempotencyKey,
                    $"Invoice {invoice.InvoiceNumber}"),
                ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Payment gateway call failed for invoice {InvoiceNumber}", invoice.InvoiceNumber);
            answer = new PaymentGatewayResult(false, null, false, "The payment processor is unavailable right now.");
        }

        if (!answer.Approved)
        {
            // FR-06 error handling: reject without marking the invoice paid, and say why.
            payment.GatewayConfirmationStatus = PaymentGatewayStatus.Declined;
            payment.FailureReason = Truncate(answer.FailureMessage ?? "Declined.", 500);
            // A declined card is a billing event, not an unauthorized-access event, so it is not logged as "Denied".
            AddAudit(db, now, invoice.CustomerAccount.EmailAddress, "Payment.Declined", invoice,
                AuditAuthorizationOutcome.SystemEvent, payment.FailureReason);
            await db.SaveChangesAsync(CancellationToken.None);

            var message = answer.InvalidBillingInformation
                ? "We couldn't validate your billing information, so your payment was not processed. " +
                  "Please check your payment details and try again. Your invoice has not been charged."
                : "Your payment was declined, so your invoice is still unpaid and you have not been charged. " +
                  "Please try a different payment method.";
            return Failure(message);
        }

        // Authorized: mark Paid, issue the receipt number.
        payment.GatewayConfirmationStatus = PaymentGatewayStatus.Authorized;
        payment.GatewayTransactionId = answer.TransactionId;
        payment.PaymentDate = now;
        payment.ReceiptNumber = $"RCT-{now:yyyyMMdd}-{payment.Id:D6}";
        invoice.Status = InvoiceStatus.Paid;
        invoice.PaidAt = now;

        var account = invoice.CustomerAccount;

        // FR-06.3 / BR-08: paying the invoice that carries the cancellation fee clears the flag - unless the customer
        // cancelled again after this invoice was issued (that newer fee is still owed).
        if (invoice.CancellationFee > 0 && account.CancellationFeeFlag)
        {
            var newerCancellation = await db.ServiceAppointments.AnyAsync(
                a => a.ServiceContract.CustomerAccountId == customerId
                     && a.TriggeredCancellationFee
                     && a.CancelledAt > invoice.IssuedAt, ct);
            if (!newerCancellation)
            {
                account.CancellationFeeFlag = false;
                account.UpdatedAt = now;
            }
        }

        // FR-06.4 / BR-07: lift the Service Hold once no overdue invoice remains.
        var otherOverdue = await db.Invoices.AnyAsync(
            i => i.CustomerAccountId == customerId && i.Id != invoice.Id && i.Status == InvoiceStatus.Overdue, ct);
        var holdLifted = false;
        var resumed = 0;
        if (account.HasOverdueBalance != otherOverdue)
        {
            account.HasOverdueBalance = otherOverdue;
            account.UpdatedAt = now;
        }

        if (!otherOverdue && account.AccountStatus == CustomerAccountStatus.ServiceHold)
        {
            account.AccountStatus = CustomerAccountStatus.Active;
            account.UpdatedAt = now;

            var suspended = await db.ServiceAppointments
                .Where(a => a.ServiceContract.CustomerAccountId == customerId
                            && a.Status == AppointmentStatus.SuspendedServiceHold)
                .ToListAsync(ct);
            foreach (var job in suspended)
                job.Status = AppointmentStatus.Scheduled;

            resumed = suspended.Count;
            holdLifted = true;
            AddAudit(db, now, "BillingService", "ServiceHold.LiftedOnPayment", invoice,
                AuditAuthorizationOutcome.SystemEvent,
                $"Overdue balance paid in full; {resumed} suspended appointment(s) returned to Scheduled.",
                nameof(CustomerAccount), customerId.ToString());
        }

        AddAudit(db, now, account.EmailAddress, "Payment.Authorized", invoice, AuditAuthorizationOutcome.Succeeded,
            $"Receipt {payment.ReceiptNumber}; {amount:C}.");

        await db.SaveChangesAsync(CancellationToken.None);

        await TrySendAsync(
            [new NotificationMessage(
                NotificationRecipientKind.Customer, account.FullName, account.EmailAddress,
                $"Payment receipt {payment.ReceiptNumber}",
                $"Thank you! We received your payment of {amount:C} for invoice {invoice.InvoiceNumber}. " +
                $"Receipt number: {payment.ReceiptNumber}.")],
            ct);

        if (holdLifted)
        {
            await TrySendAsync(
                [new NotificationMessage(
                    NotificationRecipientKind.Customer, account.FullName, account.EmailAddress,
                    "Your Service Hold has been lifted",
                    "Your overdue balance is paid in full and your scheduled services are back on the schedule.")],
                ct);
            await NotifyOfficeAdminsAsync(
                db,
                "Overdue balance resolved - scheduling can resume",
                $"{account.FullName} ({account.EmailAddress}) paid their overdue balance. Their Service Hold is lifted " +
                $"and {resumed} suspended appointment(s) are back to Scheduled. Please review the Master Schedule.",
                ct);
        }

        return CustomerOperationResult.Ok("Payment successful. Thank you!", payment.ReceiptNumber);
    }

    // ------------------------------------------------------------------------------------------------------
    // Overdue processing (FR-06.4, BR-07, UC-05 alt 1a) - run by BillingWorker
    // ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Finds invoices past their due date that are still unpaid, assesses the configured late fee once, places the
    /// account on Service Hold, suspends its upcoming appointments and notifies the customer and Office
    /// Administration. Safe to run repeatedly. Returns the number of invoices newly marked overdue.
    /// </summary>
    public async Task<int> ProcessOverdueInvoicesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var now = timeProvider.GetUtcNow();
        var today = TodayCentral(now);

        var overdue = await db.Invoices
            .Include(i => i.CustomerAccount)
            .Include(i => i.LineItems)
            .Where(i => i.Status == InvoiceStatus.Unpaid && i.DueDate < today)
            .ToListAsync(ct);

        if (overdue.Count == 0)
            return 0;

        var config = await db.SystemConfigurations.AsNoTracking().OrderBy(c => c.Id).FirstOrDefaultAsync(ct)
                     ?? new SystemConfiguration();

        var newlyHeld = new Dictionary<int, (CustomerAccount Account, int Suspended)>();

        foreach (var invoice in overdue)
        {
            // Only invoices still Unpaid are picked up, so each invoice is assessed exactly once.
            invoice.Status = InvoiceStatus.Overdue;

            if (config.LateFeeAmount > 0)
            {
                invoice.LateFee = config.LateFeeAmount;
                invoice.TotalDue += config.LateFeeAmount;
                invoice.LineItems.Add(new InvoiceLineItem
                {
                    LineItemType = InvoiceLineItemType.LateFee,
                    Description = $"Late fee - invoice past due {invoice.DueDate:MMM d, yyyy}",
                    Quantity = 1,
                    UnitPrice = config.LateFeeAmount,
                    LineTotal = config.LateFeeAmount
                });
            }

            var account = invoice.CustomerAccount;
            account.HasOverdueBalance = true;
            account.UpdatedAt = now;

            AddAudit(db, now, "BillingService", "Invoice.MarkedOverdue", invoice, AuditAuthorizationOutcome.SystemEvent,
                $"Late fee {invoice.LateFee:C} assessed; total now {invoice.TotalDue:C}.");

            if (account.AccountStatus == CustomerAccountStatus.Active && !newlyHeld.ContainsKey(account.Id))
            {
                account.AccountStatus = CustomerAccountStatus.ServiceHold;

                var suspendable = await db.ServiceAppointments
                    .Where(a => a.ServiceContract.CustomerAccountId == account.Id
                                && a.ScheduledDate >= today
                                && (a.Status == AppointmentStatus.Scheduled
                                    || a.Status == AppointmentStatus.RescheduledFridayBuffer
                                    || a.Status == AppointmentStatus.Delayed))
                    .ToListAsync(ct);
                foreach (var job in suspendable)
                    job.Status = AppointmentStatus.SuspendedServiceHold;

                newlyHeld[account.Id] = (account, suspendable.Count);
                AddAudit(db, now, "BillingService", "ServiceHold.Applied", invoice,
                    AuditAuthorizationOutcome.SystemEvent,
                    $"Account placed on Service Hold; {suspendable.Count} appointment(s) suspended.",
                    nameof(CustomerAccount), account.Id.ToString());
            }
        }

        await db.SaveChangesAsync(ct);

        // FR-06.4 / UC-05 1a: notify the customer and Office Administration.
        foreach (var (account, suspended) in newlyHeld.Values)
        {
            await TrySendAsync(
                [new NotificationMessage(
                    NotificationRecipientKind.Customer, account.FullName, account.EmailAddress,
                    "Your account is on Service Hold",
                    "An invoice on your account is past due, a late fee has been added, and your scheduled services are " +
                    "suspended until the overdue balance is paid in full. Sign in to pay your invoice.")],
                ct);
            await NotifyOfficeAdminsAsync(
                db,
                "Account placed on Service Hold",
                $"{account.FullName} ({account.EmailAddress}) has an overdue invoice. Their account is on Service Hold " +
                $"and {suspended} upcoming appointment(s) are suspended.",
                ct);
        }

        return overdue.Count;
    }

    // ------------------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------------------

    private static CustomerOperationResult Failure(string message) =>
        new() { Success = false, Message = message };

    private static CustomerOperationResult DescribeEarlierAttempt(PaymentRecord earlier) => earlier.GatewayConfirmationStatus switch
    {
        PaymentGatewayStatus.Authorized => CustomerOperationResult.Ok(
            "This payment was already processed. You were not charged again.", earlier.ReceiptNumber),
        PaymentGatewayStatus.Pending => Failure(
            "This payment is already being processed. Please wait a moment and refresh the page."),
        _ => Failure(earlier.FailureReason is { Length: > 0 }
            ? $"That payment attempt did not go through ({earlier.FailureReason}). Please try again."
            : "That payment attempt did not go through. Please try again.")
    };

    private DateOnly TodayCentral() => TodayCentral(timeProvider.GetUtcNow());

    private static DateOnly TodayCentral(DateTimeOffset now) =>
        DateOnly.FromDateTime(BusinessTime.ToCentral(now).DateTime);

    private static DateTimeOffset StartOfDayCentral(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, BusinessTime.Central.GetUtcOffset(local));
    }

    private static bool IsProjectComplete(ServiceContract project, DateTimeOffset periodEndExclusive)
    {
        var scheduled = project.Appointments.Where(a => a.Status != AppointmentStatus.Cancelled).ToList();
        if (scheduled.Count == 0)
            return project.ContractStatus == ServiceContractStatus.Completed;

        return scheduled.All(a => a.Status == AppointmentStatus.Completed
                                  && a.CompletedAt is not null
                                  && a.CompletedAt < periodEndExclusive);
    }

    private static string CategoryLabel(ServiceCategory category) => category switch
    {
        ServiceCategory.SnowRemoval => "Snow removal",
        ServiceCategory.Landscaping => "Landscaping",
        _ => "Mowing"
    };

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static async Task<string> GenerateInvoiceNumberAsync(
        GrassIsGreenerDbContext db, DateOnly periodEnd, CancellationToken ct)
    {
        const string alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var number = $"INV-{periodEnd:yyyyMM}-{RandomNumberGenerator.GetString(alphabet, 6)}";
            if (!await db.Invoices.AnyAsync(i => i.InvoiceNumber == number, ct))
                return number;
        }

        throw new InvalidOperationException("Could not generate a unique invoice number.");
    }

    private static void AddAudit(
        GrassIsGreenerDbContext db, DateTimeOffset now, string actorIdentifier, string action, Invoice invoice,
        AuditAuthorizationOutcome outcome, string? details, string? targetEntity = null, string? targetEntityId = null)
    {
        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = now,
            ActorRole = actorIdentifier == "BillingService" ? "System" : "Customer",
            ActorIdentifier = actorIdentifier,
            ActionPerformed = action,
            TargetEntity = targetEntity ?? nameof(Invoice),
            TargetEntityId = targetEntityId ?? invoice.InvoiceNumber,
            AuthorizationOutcome = outcome,
            Details = details is { Length: > 2000 } ? details[..2000] : details
        });
    }

    private async Task LogDeniedAccessAsync(
        GrassIsGreenerDbContext db, int customerId, string action, int invoiceId, CancellationToken ct)
    {
        var email = await db.CustomerAccounts.AsNoTracking()
            .Where(c => c.Id == customerId).Select(c => c.EmailAddress).FirstOrDefaultAsync(ct);

        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = timeProvider.GetUtcNow(),
            ActorRole = "Customer",
            ActorIdentifier = email ?? $"CustomerId:{customerId}",
            ActionPerformed = action,
            TargetEntity = nameof(Invoice),
            TargetEntityId = invoiceId.ToString(),
            AuthorizationOutcome = AuditAuthorizationOutcome.Denied,
            Details = $"Blocked cross-account access attempt by customer #{customerId} on invoice #{invoiceId} (BR-10)."
        });
        await db.SaveChangesAsync(ct);
    }

    private async Task NotifyOfficeAdminsAsync(
        GrassIsGreenerDbContext db, string subject, string body, CancellationToken ct)
    {
        var admins = await db.EmployeeAccounts.AsNoTracking()
            .Where(e => e.IsActive && e.Role == EmployeeRole.OfficeAdministrator)
            .Select(e => new { e.FullName, e.EmailAddress })
            .ToListAsync(ct);
        if (admins.Count == 0)
            return;

        await TrySendAsync(
            admins.Select(a => new NotificationMessage(
                NotificationRecipientKind.Employee, a.FullName, a.EmailAddress, subject, body)).ToList(),
            ct);
    }

    /// <summary>The billing change is already saved; a notification failure must never undo or hide it.</summary>
    private async Task TrySendAsync(IReadOnlyCollection<NotificationMessage> messages, CancellationToken ct)
    {
        try
        {
            await notifications.SendAsync(messages, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Notification could not be queued.");
        }
    }
}
