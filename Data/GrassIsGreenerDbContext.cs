using Microsoft.EntityFrameworkCore;
using TheGrassIsGreener.Models;

namespace TheGrassIsGreener.Data;

/// <summary>
/// Entity Framework Core database context for The Grass is Greener management system (Section 3.8).
/// All entity keys, indexes, relationships, and delete behaviors are configured via data annotations on the model classes.
/// </summary>
public class GrassIsGreenerDbContext : DbContext
{
    public GrassIsGreenerDbContext(DbContextOptions<GrassIsGreenerDbContext> options)
        : base(options)
    {
    }

    public DbSet<CustomerAccount> CustomerAccounts => Set<CustomerAccount>();
    public DbSet<Property> Properties => Set<Property>();
    public DbSet<QuoteRequest> QuoteRequests => Set<QuoteRequest>();
    public DbSet<QuoteContactLog> QuoteContactLogs => Set<QuoteContactLog>();
    public DbSet<ServiceContract> ServiceContracts => Set<ServiceContract>();
    public DbSet<ServiceAppointment> ServiceAppointments => Set<ServiceAppointment>();
    public DbSet<Crew> Crews => Set<Crew>();
    public DbSet<EmployeeAccount> EmployeeAccounts => Set<EmployeeAccount>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLineItem> InvoiceLineItems => Set<InvoiceLineItem>();
    public DbSet<PaymentRecord> PaymentRecords => Set<PaymentRecord>();
    public DbSet<CrewReport> CrewReports => Set<CrewReport>();
    public DbSet<WeatherAlert> WeatherAlerts => Set<WeatherAlert>();
    public DbSet<AnonymousReview> AnonymousReviews => Set<AnonymousReview>();
    public DbSet<NotificationLog> NotificationLogs => Set<NotificationLog>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<ServiceOffering> ServiceOfferings => Set<ServiceOffering>();
    public DbSet<ContactInquiry> ContactInquiries => Set<ContactInquiry>();
    public DbSet<ApprovedServiceZipCode> ApprovedServiceZipCodes => Set<ApprovedServiceZipCode>();
    public DbSet<SystemConfiguration> SystemConfigurations => Set<SystemConfiguration>();
    public DbSet<SecurityAlert> SecurityAlerts => Set<SecurityAlert>();
    public DbSet<BackupRun> BackupRuns => Set<BackupRun>();
    public DbSet<TechnicalTicket> TechnicalTickets => Set<TechnicalTicket>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Duplicate-charge protection: at most ONE pending payment per invoice at a time (GatewayConfirmationStatus 0 = Pending).
        // A filtered unique index cannot be expressed with data annotations, so it is configured here.
        modelBuilder.Entity<PaymentRecord>()
            .HasIndex(p => p.InvoiceId)
            .HasFilter("[GatewayConfirmationStatus] = 0")
            .IsUnique()
            .HasDatabaseName("UX_PaymentRecords_OnePendingPerInvoice");
    }

    // Audit log entries are append-only (FR-08.3, DC-04): any attempt to change or delete one through EF is rejected.
    // Hardening to consider later: also deny UPDATE/DELETE on AuditLogs to the application's database login.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardAuditLog();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        GuardAuditLog();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void GuardAuditLog()
    {
        if (ChangeTracker.Entries<AuditLog>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Audit log entries are immutable and cannot be modified or deleted.");
    }
}
