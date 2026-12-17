using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using TheGrassIsGreener.Components;
using TheGrassIsGreener.Data;
using TheGrassIsGreener.Services;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

// A DbContext factory (rather than a scoped DbContext) is the recommended pattern for Blazor Server,
// where a component's scope lives as long as the user's circuit.
builder.Services.AddDbContextFactory<GrassIsGreenerDbContext>(options =>
    options.UseSqlServer(connectionString));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<QuoteRequestService>();
builder.Services.AddScoped<CustomerAccountService>();
builder.Services.AddScoped<CustomerServicesManager>();
builder.Services.AddScoped<ContactInquiryService>();
builder.Services.AddScoped<AnonymousReviewService>();
builder.Services.AddScoped<StaffAccountService>();
builder.Services.AddScoped<CrewOperationsService>();
builder.Services.AddScoped<QuoteReviewService>();
builder.Services.AddScoped<INotificationService, OutboxNotificationService>();
builder.Services.AddScoped<MasterScheduleService>();
builder.Services.AddScoped<ScheduleConcernService>();
builder.Services.AddScoped<WeatherAlertService>();

// US 15 / US 16 (billing, payment, late fees, Service Hold) and US 17 (employee accounts, IT monitoring).
builder.Services.Configure<BillingOptions>(builder.Configuration.GetSection(BillingOptions.SectionName));
builder.Services.Configure<BusinessProfileOptions>(builder.Configuration.GetSection(BusinessProfileOptions.SectionName));
builder.Services.Configure<SecurityMonitoringOptions>(builder.Configuration.GetSection(SecurityMonitoringOptions.SectionName));
builder.Services.AddSingleton<IPaymentGateway, MockPaymentGateway>(); // swap for the real processor (SI-01)
builder.Services.AddSingleton<RequestMetrics>();
builder.Services.AddScoped<BillingService>();
builder.Services.AddScoped<EmployeeManagementService>();
builder.Services.AddScoped<ItMonitoringService>();
builder.Services.AddHostedService<BillingWorker>();
builder.Services.AddHostedService<MonitoringWorker>();
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/customer/login";
        options.AccessDeniedPath = "/customer/login";
        options.SlidingExpiration = true;
        // Deactivated employees and employees whose role changed are signed out on their next request (FR-08.1/08.2).
        options.Events.OnValidatePrincipal = StaffPrincipalValidator.ValidateAsync;
    });
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

// In development, apply pending migrations and seed reference/demo data on startup.
if (app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<GrassIsGreenerDbContext>>();
    await using var db = await dbFactory.CreateDbContextAsync();
    await db.Database.MigrateAsync();
    await DbSeeder.SeedAsync(db);
    await CustomerPortalSeeder.SeedAsync(db);
    await StaffPortalSeeder.SeedAsync(db);
    await SchedulingDemoSeeder.SeedAsync(db);
    await BillingDemoSeeder.SeedAsync(db);
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

// Response-time counters for the IT health page (FR-08.4). Blazor's own socket traffic is skipped.
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    if (path.StartsWithSegments("/_blazor") || path.StartsWithSegments("/_framework"))
    {
        await next();
        return;
    }

    var timer = Stopwatch.StartNew();
    try
    {
        await next();
    }
    finally
    {
        timer.Stop();
        context.RequestServices.GetRequiredService<RequestMetrics>()
            .Record(timer.Elapsed.TotalMilliseconds, context.Response.StatusCode >= 500);
    }
});

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapPost("/customer/logout", async (HttpContext httpContext) =>
{
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/customer/login");
});

// The scheduled backup job reports its result here; a failure alerts IT immediately (US 17).
// Example: curl -X POST https://host/api/backups -H "X-Api-Key: <Security:BackupApiKey>"
//          -H "Content-Type: application/json" -d '{"succeeded":false,"details":"disk full"}'
app.MapPost("/api/backups", async (
    BackupReport report, HttpContext http, ItMonitoringService monitoring, IOptions<SecurityMonitoringOptions> options) =>
{
    var expected = Encoding.UTF8.GetBytes(options.Value.BackupApiKey ?? string.Empty);
    var supplied = Encoding.UTF8.GetBytes(http.Request.Headers["X-Api-Key"].ToString());
    if (expected.Length == 0 || !CryptographicOperations.FixedTimeEquals(supplied, expected))
        return Results.Unauthorized();

    await monitoring.RecordBackupResultAsync(report.Succeeded, report.Details, report.CompletedAt);
    return Results.Accepted();
}).DisableAntiforgery();

if (app.Environment.IsDevelopment())
{
    // Development shortcut: run the billing checks now instead of waiting for the worker's timer.
    app.MapGet("/dev/run-billing", async (BillingService billing) =>
    {
        var today = DateOnly.FromDateTime(BusinessTime.ToCentral(DateTimeOffset.UtcNow).DateTime);
        var issued = await billing.GenerateInvoicesThroughAsync(today);
        var overdue = await billing.ProcessOverdueInvoicesAsync();
        return Results.Text($"Invoices issued: {issued}. Invoices marked overdue: {overdue}.");
    });
}

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
