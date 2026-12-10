using Insgram_Manager.Components;
using Insgram_Manager.Data;
using Insgram_Manager.Extensions;
using Insgram_Manager.Hubs;
using Insgram_Manager.Infrastructure;
using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

AppDataFolder.Use(builder.Configuration, builder.Environment.ContentRootPath);

// The website and the desktop app run from different folders, but read the same protected settings.
builder.Services.AddDataProtection().SetApplicationName("InsgramManager");
 
// --- Serilog ---
builder.Host.UseSerilog((context, configuration) =>
    configuration.ReadFrom.Configuration(context.Configuration));

// --- Blazor ---
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// --- Ant Design Blazor ---
builder.Services.AddAntDesign();

// --- Entity Framework Core (SQLite) ---
builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection")));

// --- SignalR ---
builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 100 * 1024 * 1024; // 100MB — matches Blazor circuit limit
});

// --- Application Services ---
builder.Services.AddApplication();

// --- Infrastructure (Persistence, FileSystem, ZIP, HTML, Options, AutoMapper, FluentValidation) ---
builder.Services.AddInfrastructure(builder.Configuration);

// --- Import Module (Phase 2 forward declarations) ---
builder.Services.AddImport();

// --- Communication Module (Phase 6 — Instagram Communication Engine) ---
builder.Services.AddCommunication();

// --- Authentication Module (Playwright-based Instagram Browser Authentication) ---
builder.Services.AddAuthentication(builder.Configuration);

// --- Background Worker (Phase 5 — Automation Engine) ---
builder.Services.AddHostedService<Insgram_Manager.BackgroundJobs.BackgroundJobWorker>();

var app = builder.Build();

// --- The desktop app starts this one and takes it down with it ---
if (int.TryParse(app.Configuration["parent"], out var parentId))
    _ = StopWithParentAsync(parentId, app.Lifetime);

// --- Database Initialization ---
using (var scope = app.Services.CreateScope())
{
    await DbInitializer.InitializeAsync(scope.ServiceProvider);
}

await app.Services.GetRequiredService<IPhoneAccess>().LoadAsync();
PhoneListener.Open(app);

// --- HTTP Pipeline ---
app.UseMiddleware<PhoneGate>();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

// Without its own https address, a redirect would lead to the one for phones.
if (app.Configuration["urls"]?.Split(';').FirstOrDefault(u => u.StartsWith("https://")) is { } secureUrl)
{
    app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.HttpsPolicy.HttpsRedirectionOptions>>()
        .Value.HttpsPort = BindingAddress.Parse(secureUrl).Port;
    app.UseHttpsRedirection();
}

app.UseAntiforgery();
app.MapStaticAssets();
 
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// --- Google Drive sign-in returns here ---
app.MapGet("/google-drive/callback", async (string? state, string? code, Insgram_Manager.Interfaces.IGoogleDriveService drive, CancellationToken cancellationToken) =>
    Results.LocalRedirect(await drive.CompleteConsentAsync(state, code, cancellationToken) ? "/import?drive=connected" : "/import?drive=failed"));

// --- Photos and videos from the imported export ---
app.MapGet("/export-media/{**path}", async (string path, HttpContext http, Insgram_Manager.Interfaces.IExportLibrary library,
    Insgram_Manager.Interfaces.Authentication.IAccountLock accountLock) =>
{
    if (await accountLock.IsLockedAsync() || library.FindMedia(path) is not { } file)
        return Results.NotFound();

    // Private photos: no other website may embed them, and no shared cache may keep them.
    http.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
    http.Response.Headers.XContentTypeOptions = "nosniff";
    http.Response.Headers.CacheControl = "private, max-age=86400";
    return Results.File(file, Insgram_Manager.Import.Parsers.ExportCatalog.GetMediaType(file), enableRangeProcessing: true);
});

// --- Lets the desktop app find a running copy ---
app.MapGet("/app-info", () => "Insgram Manager");

// --- SignalR Hub Endpoint ---
app.MapHub<NotificationHub>("/hubs/notifications");

app.Run();

static async Task StopWithParentAsync(int parentId, IHostApplicationLifetime lifetime)
{
    try
    {
        using var parent = System.Diagnostics.Process.GetProcessById(parentId);
        await parent.WaitForExitAsync();
    }
    catch (ArgumentException)
    {
        // It is already closed.
    }

    // Before the start is finished there is nothing to stop in order.
    if (!lifetime.ApplicationStarted.IsCancellationRequested)
        Environment.Exit(0);

    lifetime.StopApplication();
}
