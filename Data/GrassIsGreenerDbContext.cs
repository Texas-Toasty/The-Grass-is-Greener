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
}
