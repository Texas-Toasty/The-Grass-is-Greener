using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Models;
using TheGrassIsGreener.Services;

namespace TheGrassIsGreener.Data;

/// <summary>
/// Development-only demo invoices for billing (US-15) and the late-fee / Service Hold rules (US-16). Safe to run
/// repeatedly; does nothing once any invoice exists.
///
///  - Alex Johnson: one PAID invoice (shows a receipt) and one UNPAID invoice that includes a cancellation fee line,
///    with the cancellation fee flag set. Paying the unpaid invoice clears the flag.
///  - Morgan Lee (commercial): one UNPAID invoice whose due date has already passed. The billing worker (or
///    /dev/run-billing) marks it overdue, adds the late fee and puts the account on Service Hold; paying it lifts the hold.
/// </summary>
public static class BillingDemoSeeder
{
    public static async Task SeedAsync(GrassIsGreenerDbContext db, CancellationToken ct = default)
    {
        if (await db.Invoices.AnyAsync(ct))
            return;

        var config = await db.SystemConfigurations.AsNoTracking().OrderBy(c => c.Id).FirstOrDefaultAsync(ct)
                     ?? new SystemConfiguration();
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(BusinessTime.ToCentral(now).DateTime);

        var alex = await db.CustomerAccounts.FirstOrDefaultAsync(c => c.EmailAddress == "alex.johnson@example.com", ct);
        if (alex is not null)
        {
            var contract = await db.ServiceContracts.AsNoTracking().OrderBy(c => c.Id)
                .FirstOrDefaultAsync(c => c.CustomerAccountId == alex.Id, ct);

            var paid = NewInvoice(alex, "INV-DEMO-0001", today.AddDays(-45), today.AddDays(-15), today.AddDays(-15),
                InvoiceStatus.Paid, now.AddDays(-45), config, cancellationFee: 0m,
                (contract?.Id, "Mowing visit - 1425 9th St S - completed May 12", 45m),
                (contract?.Id, "Mowing visit - 1425 9th St S - completed May 19", 45m));
            paid.PaidAt = now.AddDays(-20);
            paid.PaymentRecords.Add(new PaymentRecord
            {
                PaymentDate = now.AddDays(-20),
                AmountPaid = paid.TotalDue,
                GatewayConfirmationStatus = PaymentGatewayStatus.Authorized,
                GatewayTransactionId = "txn_demo_000001",
                ReceiptNumber = "RCT-DEMO-000001",
                IdempotencyKey = "seed-alex-paid"
            });

            var open = NewInvoice(alex, "INV-DEMO-0002", today.AddDays(-20), today.AddDays(-1), today.AddDays(20),
                InvoiceStatus.Unpaid, now.AddDays(-10), config, config.CancellationFeeAmount,
                (contract?.Id, "Mowing visit - 1425 9th St S - completed June 2", 45m),
                (contract?.Id, "Mowing visit - 1425 9th St S - completed June 9", 45m));

            db.Invoices.AddRange(paid, open);
            alex.CancellationFeeFlag = true; // the fee on INV-DEMO-0002 is still owed until that invoice is paid
        }

        var morgan = await db.CustomerAccounts.FirstOrDefaultAsync(
            c => c.EmailAddress == "morgan.lee@fargoproperties.example.com", ct);
        if (morgan is not null)
        {
            var contract = await db.ServiceContracts.AsNoTracking().OrderBy(c => c.Id)
                .FirstOrDefaultAsync(c => c.CustomerAccountId == morgan.Id, ct);

            db.Invoices.Add(NewInvoice(morgan, "INV-DEMO-0003", today.AddDays(-50), today.AddDays(-20), today.AddDays(-1),
                InvoiceStatus.Unpaid, now.AddDays(-30), config, cancellationFee: 0m,
                (contract?.Id, "Snow removal visit - commercial lot - completed Jan 14", 180m),
                (contract?.Id, "Snow removal visit - commercial lot - completed Jan 21", 180m)));
        }

        await db.SaveChangesAsync(ct);
    }

    private static Invoice NewInvoice(
        CustomerAccount account, string number, DateOnly periodStart, DateOnly periodEnd, DateOnly dueDate,
        InvoiceStatus status, DateTimeOffset issuedAt, SystemConfiguration config, decimal cancellationFee,
        params (int? ContractId, string Description, decimal Price)[] visits)
    {
        var invoice = new Invoice
        {
            InvoiceNumber = number,
            CustomerAccountId = account.Id,
            BillingPeriodStart = periodStart,
            BillingPeriodEnd = periodEnd,
            DueDate = dueDate,
            Status = status,
            IssuedAt = issuedAt,
            SellerName = "The Grass is Greener",
            SellerAddress = "Fargo, ND",
            SellerContact = string.Empty,
            BuyerName = account.FullName,
            BuyerEmail = account.EmailAddress,
            BuyerPhone = account.PhoneNumber,
            PaymentTerms = $"Payment is due within 30 days of the invoice date ({dueDate:MMM d, yyyy}). " +
                           $"A late fee of {config.LateFeeAmount:C} is added to invoices unpaid after the due date, and " +
                           "scheduled services are placed on hold until the balance is paid in full."
        };

        foreach (var (contractId, description, price) in visits)
        {
            invoice.LineItems.Add(new InvoiceLineItem
            {
                ServiceContractId = contractId,
                LineItemType = InvoiceLineItemType.ServiceCharge,
                Description = description,
                Quantity = 1,
                UnitPrice = price,
                LineTotal = price
            });
        }

        invoice.ServiceSubtotal = visits.Sum(v => v.Price);
        invoice.CancellationFee = cancellationFee;
        if (cancellationFee > 0)
        {
            invoice.LineItems.Add(new InvoiceLineItem
            {
                LineItemType = InvoiceLineItemType.CancellationFee,
                Description = "Same-day / last-minute cancellation fee",
                Quantity = 1,
                UnitPrice = cancellationFee,
                LineTotal = cancellationFee
            });
        }

        invoice.TotalDue = invoice.ServiceSubtotal + cancellationFee;
        return invoice;
    }
}
