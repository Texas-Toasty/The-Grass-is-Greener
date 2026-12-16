using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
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
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/customer/login";
        options.AccessDeniedPath = "/customer/login";
        options.SlidingExpiration = true;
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

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapPost("/customer/logout", async (HttpContext httpContext) =>
{
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/customer/login");
});

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
