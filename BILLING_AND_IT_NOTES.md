# US-15 / US-16 / US-17 implementation notes (Billing, Service Hold, IT accounts & monitoring)

> This code was written without a compiler available, so **build it first** and fix any typos (they should be few).

## 1. Set it up (required once)

The models changed, so create the EF migration before running (the app calls `MigrateAsync` on startup in Development and
will refuse to start with pending model changes).

Package Manager Console (Tools > NuGet Package Manager), project **TheGrassIsGreener**:

    Add-Migration AddBillingAndItMonitoring
    Update-Database

CLI alternative: `dotnet ef migrations add AddBillingAndItMonitoring` then `dotnet ef database update`.

The migration adds: 7 seller/buyer/terms columns on `Invoices`; `IdempotencyKey` + `ReceiptNumber` on `PaymentRecords`
(unique key, plus a filtered unique index allowing one pending payment per invoice); a unique index on
`InvoiceLineItems.ServiceAppointmentId` (an appointment can only be billed once); tables `SecurityAlerts`, `BackupRuns`,
`TechnicalTickets`. Review the generated file before committing it.

## 2. Try it (Development)

Sign-in pages have quick sign-in buttons. New/changed demo data: an IT Specialist (Imani Brooks) and demo invoices.

| Story | Try this |
|---|---|
| US-15 | Customer **Alex Johnson** > *My Invoices* > open INV-DEMO-0002 > pay. Try the TEST options (declined / invalid billing): the invoice stays unpaid and a message is shown. Pay with the saved profile: invoice becomes Paid, receipt page appears. INV-DEMO-0001 is already paid (receipt). |
| US-15 AC9 | Sign in as **Olivia Martin** (Office Admin) > *Invoice Lookup*: search, open an invoice. No pay/edit controls exist. |
| US-16 AC1-2 | Alex has the cancellation fee flag set and INV-DEMO-0002 carries the fee line. Paying it clears the flag (*My Services* page shows the warning disappear). |
| US-16 AC3-8 | **Morgan Lee** (commercial) has INV-DEMO-0003, already past due. Within ~15 s of startup the billing worker (or browse to `/dev/run-billing`) adds the late fee, sets Service Hold and suspends upcoming appointments, and queues notifications (see `NotificationLogs`). Sign in as Morgan, pay the invoice: hold lifts, appointments return to Scheduled, office is notified. |
| US-17 | Sign in as **Imani Brooks** > *Employee Accounts* (create / edit / change role / deactivate; try deactivating Imani: refused as last IT Specialist) and *System Health*. Deactivate an employee who is signed in elsewhere: their next page load signs them out. |
| US-17 alerts | Fail staff sign-in 5 times with the same unknown email: alert appears on System Health. Report a failed backup: see below. |

Backup failure alert (Development key is in `appsettings.Development.json`):

    curl -k -X POST https://localhost:<port>/api/backups -H "X-Api-Key: dev-backup-key" -H "Content-Type: application/json" -d "{\"succeeded\":false,\"details\":\"disk full\"}"

In production set `Security:BackupApiKey` through user-secrets / environment variables, and have the real backup job call that endpoint.

## 3. How it fits the existing code
- New services follow your patterns: `IDbContextFactory`, `CustomerOperationResult` / `StaffOperationResult`,
  `StaffAccess.RequireRoleAsync` (role check + denial audit), `INotificationService` outbox, cross-account denial audit
  like `CustomerServicesManager`.
- Uses existing fields: `CancellationFeeFlag`, `HasOverdueBalance`, `AccountStatus.ServiceHold`,
  `AppointmentStatus.SuspendedServiceHold`, `SystemConfiguration.LateFeeAmount` / `CancellationFeeAmount`,
  `BillingProfileReference`. The manual *Clear hold* on the crew admin page still works.
- Edited existing files: `Program.cs`, `appsettings*.json`, `GrassIsGreenerDbContext.cs` (+DbSets, filtered index,
  audit-log immutability guard), `Invoice`, `InvoiceLineItem`, `PaymentRecord`, `Enums.cs`, `NavMenu.razor`,
  `StaffLogin.razor`, `CustomerLogin.razor`, `StaffPortalSeeder.cs`.

## 4. Decisions worth reviewing
1. **Invoicing trigger:** a background worker (hourly, `Billing:WorkerIntervalMinutes`) bills everything completed before
   the start of the current month; per-visit contracts get one line per completed appointment at `ApprovedPricing`,
   landscaping projects one line once complete. Re-running never double-bills. Confirm `ApprovedPricing` is per visit.
2. **Invoices are self-contained records:** seller (from `Business` config), buyer and payment terms are copied onto the
   invoice; each line points at its contract/appointment. No tax field (not in the SRS).
3. **Access:** customers own invoices only; Office Administrators read-only; Crew and IT have no invoice access
   (attempts are audit-logged).
4. **Duplicate-charge protection:** one idempotency key per payment form + unique indexes (one pending payment per
   invoice) + a re-check after claiming the pending slot. The mock gateway is idempotent per key like real ones.
5. **Cancellation flag clearing:** paying the invoice that carries the fee clears the flag unless the customer
   cancelled again after that invoice was issued. A fee is not re-billed while an earlier unpaid invoice carries it.
6. **Service Hold:** applied only to `Active` accounts; only future-dated Scheduled / Friday-buffer / Delayed
   appointments are suspended. On lift, ALL suspended appointments return to Scheduled (same as the existing manual
   clear) and the office is told to review the schedule.
7. **Employee roles:** IT changes roles; the role-to-permission mapping stays in code (DC-02). Role changes are blocked
   while someone leads a crew or is a crew member (crew membership is managed elsewhere). Accounts are deactivated, never
   deleted.
8. **Audit immutability** is enforced in EF (`SaveChanges` rejects edits/deletes of `AuditLog`). Hardening to add:
   deny UPDATE/DELETE on `AuditLogs` for the app's database login.

## 5. Known gaps
- `MockPaymentGateway` stands in for the real processor (SI-01); notifications go to the outbox only (SI-03).
- Sign-in is still email-only (existing dev-grade design), so "repeated unauthorized access" covers unknown-email
  sign-ins and denied actions, not wrong passwords.
- Uptime is for the current server process; performance is in-memory request timing (resets on restart).
- No automated tests were added (the repo has no test project and this could not be run here). Billing is the best
  candidate: duplicate payment, wrong-customer access, late fee once, hold lift. Use SQL Server LocalDB for them, since the
  filtered indexes matter.
- Overdue/late-fee logic uses Central Time dates (`BusinessTime`), matching the rest of the app.
