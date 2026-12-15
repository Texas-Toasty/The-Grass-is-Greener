using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Office Administrator workflow for incoming quote requests: queue, review, customer contact tracking,
/// approve/decline, and service contract activation (US-07; FR-01.5, FR-03.4, UC-01, UC-03; BR-03, BR-06).
///
/// Every operation takes the acting employee's id and re-verifies on the server that they are an active
/// Office Administrator (DC-01, BR-15). Failed checks are written to the audit log (FR-08.3), and successful
/// state changes are audited too (DC-04).
/// </summary>
public class QuoteReviewService(
    IDbContextFactory<GrassIsGreenerDbContext> dbFactory,
    TimeProvider timeProvider)
{
    // ----------------------------------------------------------------------------------------------
    // Queue (AC 1, 2)
    // ----------------------------------------------------------------------------------------------

    public async Task<QuoteReviewResult<QuoteQueueView>> GetQueueAsync(
        int employeeId, QuoteQueueFilter filter, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await RequireOfficeAdminAsync(db, employeeId, "QuoteRequest.ViewQueue", null, ct) is null)
            return QuoteReviewResult<QuoteQueueView>.FromFailure(QuoteReviewResult.Forbidden());

        var items = await ApplyFilter(db, filter)
            .Select(x => new QuoteQueueItem(
                x.Id,
                x.ReferenceNumber,
                x.RequesterName,
                x.RequestedServiceCategory,
                x.PropertyType,
                x.PropertyZipCode,
                x.SubmittedAt,
                x.BusinessDaySlaDeadline,
                x.SlaStatus,
                x.ReviewStatus,
                x.RequiresCommercialApproval,
                db.ServiceContracts.Any(c => c.QuoteRequestId == x.Id)))
            .ToListAsync(ct);

        // Same-day (business-hour) requests first, most urgent deadline first (FR-03.4); the rest oldest first.
        // Sorted in memory: queues are small and this avoids provider-specific null ordering.
        var ordered = filter == QuoteQueueFilter.Open
            ? items.OrderByDescending(i => i.IsSameDayPending)
                   .ThenBy(i => i.SlaDeadline ?? DateTimeOffset.MaxValue)
                   .ThenBy(i => i.SubmittedAt)
                   .ToList()
            : items.OrderByDescending(i => i.SubmittedAt).ToList();

        var now = timeProvider.GetUtcNow();
        var open = ApplyFilter(db, QuoteQueueFilter.Open);
        var counts = new QuoteQueueCounts(
            Open: await open.CountAsync(ct),
            OpenOverdue: await open.CountAsync(
                x => x.SlaStatus == QuoteSlaStatus.PendingSameDay && x.BusinessDaySlaDeadline < now, ct),
            AwaitingCustomer: await ApplyFilter(db, QuoteQueueFilter.AwaitingCustomer).CountAsync(ct),
            Converted: await ApplyFilter(db, QuoteQueueFilter.Converted).CountAsync(ct),
            Declined: await ApplyFilter(db, QuoteQueueFilter.Declined).CountAsync(ct));

        return QuoteReviewResult<QuoteQueueView>.WithData(new QuoteQueueView(ordered, counts));
    }

    // ----------------------------------------------------------------------------------------------
    // Review detail (AC 3, 4)
    // ----------------------------------------------------------------------------------------------

    public async Task<QuoteReviewResult<QuoteReviewDetail>> GetDetailAsync(
        int employeeId, int quoteRequestId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await RequireOfficeAdminAsync(db, employeeId, "QuoteRequest.ViewDetail", quoteRequestId, ct) is null)
            return QuoteReviewResult<QuoteReviewDetail>.FromFailure(QuoteReviewResult.Forbidden());

        var request = await db.QuoteRequests
            .AsNoTracking()
            .Include(q => q.ContactLogs).ThenInclude(l => l.ContactedByEmployee)
            .Include(q => q.ReviewedByEmployee)
            .Include(q => q.ConvertedServiceContract)
            .FirstOrDefaultAsync(q => q.Id == quoteRequestId, ct);

        if (request is null)
            return QuoteReviewResult<QuoteReviewDetail>.FromFailure(QuoteReviewResult.NotFound());

        var category = request.RequestedServiceCategory;
        var offering = await db.ServiceOfferings
            .AsNoTracking()
            .Where(o => o.IsActive && o.ServiceCategory == category)
            .OrderBy(o => o.Id)
            .FirstOrDefaultAsync(ct);

        var email = request.EmailAddress;
        var existingCustomer = await db.CustomerAccounts
            .AsNoTracking()
            .Where(a => a.EmailAddress == email)
            .OrderBy(a => a.Id)
            .FirstOrDefaultAsync(ct);

        return QuoteReviewResult<QuoteReviewDetail>.WithData(
            new QuoteReviewDetail(request, offering, existingCustomer));
    }

    // ----------------------------------------------------------------------------------------------
    // Record customer contact (AC 6, BR-06)
    // ----------------------------------------------------------------------------------------------

    public async Task<QuoteReviewResult> RecordContactAsync(
        int employeeId, int quoteRequestId, QuoteContactInput input, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await RequireOfficeAdminAsync(db, employeeId, "QuoteRequest.RecordContact", quoteRequestId, ct);
        if (employee is null)
            return QuoteReviewResult.Forbidden();

        var errors = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(input.Notes))
            errors[nameof(QuoteContactInput.Notes)] = "Please describe the conversation or message.";
        else if (input.Notes.Trim().Length > 1000)
            errors[nameof(QuoteContactInput.Notes)] = "Notes must be 1000 characters or fewer.";
        if (!Enum.IsDefined(input.Method))
            errors[nameof(QuoteContactInput.Method)] = "Please choose how the customer was contacted.";
        if (errors.Count > 0)
            return QuoteReviewResult.Invalid(errors);

        var quote = await db.QuoteRequests.FirstOrDefaultAsync(q => q.Id == quoteRequestId, ct);
        if (quote is null)
            return QuoteReviewResult.NotFound();

        if (!IsOpen(quote))
            return QuoteReviewResult.RuleViolation("Contact can only be recorded on requests that are still open.");

        var now = timeProvider.GetUtcNow();

        db.QuoteContactLogs.Add(new QuoteContactLog
        {
            QuoteRequestId = quote.Id,
            ContactedByEmployeeId = employee.Id,
            ContactedAt = now,
            Method = input.Method,
            Notes = input.Notes.Trim()
        });

        if (quote.ReviewStatus == QuoteReviewStatus.PendingOfficeReview)
            quote.ReviewStatus = QuoteReviewStatus.CustomerContacted;

        // BR-06: the first contact settles whether the same-business-day deadline was met.
        if (quote.SlaStatus == QuoteSlaStatus.PendingSameDay)
        {
            quote.SlaStatus = quote.BusinessDaySlaDeadline is { } deadline && now > deadline
                ? QuoteSlaStatus.Missed
                : QuoteSlaStatus.Met;
        }

        quote.ReviewedByEmployeeId = employee.Id;
        quote.ReviewedAt = now;

        Audit(db, employee, "QuoteRequest.ContactRecorded", quote, $"Method: {input.Method}", now);
        await db.SaveChangesAsync(ct);

        return QuoteReviewResult.Ok("Customer contact recorded.");
    }

    // ----------------------------------------------------------------------------------------------
    // Approve / decline (AC 5, 7)
    // ----------------------------------------------------------------------------------------------

    public async Task<QuoteReviewResult> ApproveAsync(
        int employeeId, int quoteRequestId, QuoteApprovalInput input, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await RequireOfficeAdminAsync(db, employeeId, "QuoteRequest.Approve", quoteRequestId, ct);
        if (employee is null)
            return QuoteReviewResult.Forbidden();

        var quote = await db.QuoteRequests.FirstOrDefaultAsync(q => q.Id == quoteRequestId, ct);
        if (quote is null)
            return QuoteReviewResult.NotFound();

        var errors = new Dictionary<string, string>();
        if (input.QuotedPrice is not > 0m)
            errors[nameof(QuoteApprovalInput.QuotedPrice)] = "Quoted price must be greater than zero.";
        else if (input.QuotedPrice > 1_000_000m)
            errors[nameof(QuoteApprovalInput.QuotedPrice)] = "Quoted price is too large.";
        if (input.Notes is { Length: > 2000 })
            errors[nameof(QuoteApprovalInput.Notes)] = "Notes must be 2000 characters or fewer.";

        // AC5 / FR-02.2: commercial pricing and scheduling need explicit Office Administrator approval.
        if (quote.RequiresCommercialApproval && !input.ConfirmCommercialApproval)
            errors[nameof(QuoteApprovalInput.ConfirmCommercialApproval)] =
                "Commercial pricing and scheduling require your approval. Please confirm to continue.";
        if (errors.Count > 0)
            return QuoteReviewResult.Invalid(errors);

        // BR-06 / STD 4.2.1: the customer must have been contacted before a decision is recorded.
        if (quote.ReviewStatus == QuoteReviewStatus.PendingOfficeReview)
            return QuoteReviewResult.RuleViolation("Record customer contact before approving this request.");
        if (quote.ReviewStatus != QuoteReviewStatus.CustomerContacted)
            return QuoteReviewResult.RuleViolation("This request has already been decided.");
        if (!quote.ServiceAreaValidated)
            return QuoteReviewResult.RuleViolation(
                "This request is not validated for the Fargo-Moorhead service area (BR-02) and cannot be approved.");

        var now = timeProvider.GetUtcNow();
        quote.ReviewStatus = QuoteReviewStatus.Approved;
        quote.QuotedPrice = Math.Round(input.QuotedPrice!.Value, 2);
        quote.ReviewNotes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        quote.ReviewedByEmployeeId = employee.Id;
        quote.ReviewedAt = now;
        if (quote.RequiresCommercialApproval)
            quote.CommercialApprovedAt = now;

        Audit(db, employee, "QuoteRequest.Approved", quote, $"Quoted price: {quote.QuotedPrice:C}", now);
        await db.SaveChangesAsync(ct);

        return QuoteReviewResult.Ok("Quote approved. Once the customer accepts, activate the service contract.");
    }

    public async Task<QuoteReviewResult> DeclineAsync(
        int employeeId, int quoteRequestId, QuoteDeclineInput input, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await RequireOfficeAdminAsync(db, employeeId, "QuoteRequest.Decline", quoteRequestId, ct);
        if (employee is null)
            return QuoteReviewResult.Forbidden();

        var errors = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(input.Reason))
            errors[nameof(QuoteDeclineInput.Reason)] = "Please record why the request is being declined.";
        else if (input.Reason.Trim().Length > 2000)
            errors[nameof(QuoteDeclineInput.Reason)] = "Reason must be 2000 characters or fewer.";
        if (errors.Count > 0)
            return QuoteReviewResult.Invalid(errors);

        var quote = await db.QuoteRequests.FirstOrDefaultAsync(q => q.Id == quoteRequestId, ct);
        if (quote is null)
            return QuoteReviewResult.NotFound();

        if (quote.ReviewStatus == QuoteReviewStatus.PendingOfficeReview)
            return QuoteReviewResult.RuleViolation("Record customer contact before declining this request.");
        if (quote.ReviewStatus != QuoteReviewStatus.CustomerContacted)
            return QuoteReviewResult.RuleViolation("This request has already been decided.");

        var now = timeProvider.GetUtcNow();
        quote.ReviewStatus = QuoteReviewStatus.Declined;
        quote.ReviewNotes = input.Reason.Trim();
        quote.ReviewedByEmployeeId = employee.Id;
        quote.ReviewedAt = now;

        Audit(db, employee, "QuoteRequest.Declined", quote, null, now);
        await db.SaveChangesAsync(ct);

        return QuoteReviewResult.Ok("Quote request declined.");
    }

    // ----------------------------------------------------------------------------------------------
    // Customer accepted: activate service contract (AC 8, UC-03 step 3)
    // ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Called once the customer has accepted the approved quote. Creates the customer account and property
    /// when they do not exist yet (matching on email and address), then creates an active service contract.
    /// Recurring appointments are scheduled afterwards on the Master Schedule (BR-04, BR-15).
    /// </summary>
    public async Task<QuoteReviewResult> ActivateContractAsync(
        int employeeId, int quoteRequestId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var employee = await RequireOfficeAdminAsync(db, employeeId, "QuoteRequest.ActivateContract", quoteRequestId, ct);
        if (employee is null)
            return QuoteReviewResult.Forbidden();

        var quote = await db.QuoteRequests
            .Include(q => q.ConvertedServiceContract)
            .FirstOrDefaultAsync(q => q.Id == quoteRequestId, ct);
        if (quote is null)
            return QuoteReviewResult.NotFound();

        if (quote.ConvertedServiceContract is not null)
            return QuoteReviewResult.RuleViolation("A service contract has already been created for this request.");
        if (quote.ReviewStatus != QuoteReviewStatus.Approved || quote.QuotedPrice is not > 0m)
            return QuoteReviewResult.RuleViolation("Only approved quotes with a quoted price can be activated.");

        // BR-03: mowing and snow removal may only become recurring seasonal contracts.
        var seasonalRequired = QuoteRequestService.RequiresSeasonalContract(quote.RequestedServiceCategory);
        if (seasonalRequired && quote.ContractType != ContractTermType.SeasonalRecurring)
            return QuoteReviewResult.RuleViolation(
                "Mowing and snow removal must be a recurring seasonal contract (BR-03).");

        var now = timeProvider.GetUtcNow();
        var email = quote.EmailAddress;

        var account = await db.CustomerAccounts
            .Where(a => a.EmailAddress == email)
            .OrderBy(a => a.Id)
            .FirstOrDefaultAsync(ct);

        if (account is null)
        {
            account = new CustomerAccount
            {
                CustomerType = quote.PropertyType == PropertyType.Commercial
                    ? CustomerType.Commercial
                    : CustomerType.Residential,
                FullName = quote.RequesterName,
                PhoneNumber = quote.PhoneNumber,
                EmailAddress = quote.EmailAddress,
                AccountStatus = CustomerAccountStatus.Active,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.CustomerAccounts.Add(account);
        }

        var street = quote.PropertyStreetAddress;
        var zip = quote.PropertyZipCode;
        var property = account.Id == 0
            ? null
            : await db.Properties.FirstOrDefaultAsync(
                p => p.CustomerAccountId == account.Id && p.StreetAddress == street && p.ZipCode == zip, ct);

        if (property is null)
        {
            property = new Property
            {
                CustomerAccount = account,
                StreetAddress = quote.PropertyStreetAddress,
                ZipCode = quote.PropertyZipCode,
                ServiceAreaValidated = quote.ServiceAreaValidated,
                PropertyType = quote.PropertyType,
                SpecialInstructions = quote.PropertyNotes
            };
            db.Properties.Add(property);
        }

        var contract = new ServiceContract
        {
            CustomerAccount = account,
            Property = property,
            OriginatingQuoteRequest = quote,
            ServiceCategory = quote.RequestedServiceCategory,
            SeasonalTerm = quote.ContractType,
            TermDescription = seasonalRequired
                ? "Recurring seasonal contract"
                : "Approved landscaping project scope",
            ApprovedPricing = quote.QuotedPrice.Value,
            // A customer already on Service Hold (BR-07) gets the contract, but it stays on hold.
            ContractStatus = account.AccountStatus == CustomerAccountStatus.ServiceHold
                ? ServiceContractStatus.OnHold
                : ServiceContractStatus.Active,
            CreatedAt = now
        };
        db.ServiceContracts.Add(contract);

        quote.CustomerAcceptedAt = now;
        quote.ReviewedByEmployeeId = employee.Id;
        quote.ReviewedAt = now;

        Audit(db, employee, "QuoteRequest.ContractActivated", quote,
            $"Service: {quote.RequestedServiceCategory}; price: {quote.QuotedPrice:C}", now);

        // Single SaveChanges: account, property, contract and quote update commit together or not at all.
        await db.SaveChangesAsync(ct);

        return QuoteReviewResult.Ok(
            "Service contract activated. Next, schedule the recurring appointments on the Master Schedule.",
            contract.Id);
    }

    // ----------------------------------------------------------------------------------------------
    // Helpers
    // ----------------------------------------------------------------------------------------------

    private static bool IsOpen(QuoteRequest quote) =>
        quote.ReviewStatus is QuoteReviewStatus.PendingOfficeReview or QuoteReviewStatus.CustomerContacted;

    private static IQueryable<QuoteRequest> ApplyFilter(GrassIsGreenerDbContext db, QuoteQueueFilter filter)
    {
        var all = db.QuoteRequests.AsNoTracking();
        return filter switch
        {
            QuoteQueueFilter.Open => all.Where(x =>
                x.ReviewStatus == QuoteReviewStatus.PendingOfficeReview
                || x.ReviewStatus == QuoteReviewStatus.CustomerContacted),
            QuoteQueueFilter.AwaitingCustomer => all.Where(x =>
                x.ReviewStatus == QuoteReviewStatus.Approved
                && !db.ServiceContracts.Any(c => c.QuoteRequestId == x.Id)),
            QuoteQueueFilter.Converted => all.Where(x =>
                db.ServiceContracts.Any(c => c.QuoteRequestId == x.Id)),
            QuoteQueueFilter.Declined => all.Where(x => x.ReviewStatus == QuoteReviewStatus.Declined),
            _ => all
        };
    }

    /// <summary>
    /// Confirms the acting employee exists, is active and is an Office Administrator (BR-15, FR-08.2).
    /// Returns null (and audits the denial) otherwise.
    /// </summary>
    private async Task<EmployeeAccount?> RequireOfficeAdminAsync(
        GrassIsGreenerDbContext db, int employeeId, string action, int? quoteRequestId, CancellationToken ct)
    {
        var employee = await db.EmployeeAccounts.FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (employee is { IsActive: true, Role: EmployeeRole.OfficeAdministrator })
            return employee;

        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = timeProvider.GetUtcNow(),
            ActorEmployeeId = employee?.Id,
            ActorIdentifier = employee?.EmailAddress,
            ActorRole = employee?.Role.ToString() ?? "Unknown",
            ActionPerformed = action,
            TargetEntity = nameof(QuoteRequest),
            TargetEntityId = quoteRequestId?.ToString(),
            AuthorizationOutcome = AuditAuthorizationOutcome.Denied,
            Details = "Only active Office Administrators may review quote requests."
        });
        await db.SaveChangesAsync(ct);
        return null;
    }

    private static void Audit(
        GrassIsGreenerDbContext db, EmployeeAccount actor, string action, QuoteRequest quote,
        string? details, DateTimeOffset now)
    {
        var text = $"Reference {quote.ReferenceNumber}" + (details is null ? "" : $"; {details}");
        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = now,
            ActorEmployeeId = actor.Id,
            ActorIdentifier = actor.EmailAddress,
            ActorRole = actor.Role.ToString(),
            ActionPerformed = action,
            TargetEntity = nameof(QuoteRequest),
            TargetEntityId = quote.Id.ToString(),
            AuthorizationOutcome = AuditAuthorizationOutcome.Succeeded,
            Details = text
        });
    }
}
