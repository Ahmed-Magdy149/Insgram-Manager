using Insgram_Manager.Components;
using Insgram_Manager.Data;
using Insgram_Manager.Extensions;
using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Infrastructure;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Insgram_Manager.Services;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

AppDataFolder.Use(builder.Configuration, builder.Environment.ContentRootPath);

builder.Host.UseSerilog((context, configuration) =>
    configuration.ReadFrom.Configuration(context.Configuration));

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// --- The app itself, the same as on the computer and the phone ---
builder.Services.AddInsgram(builder.Configuration);
builder.Services.AddInstagramBrowser(builder.Configuration);
builder.Services.AddScoped<IAppPlatform, BrowserPlatform>();

var app = builder.Build();

if (!await AppInstance.TryTakeAsync())
{
    app.Logger.LogError("{Reason}", AppInstance.AlreadyOpen);
    return;
}

using (var scope = app.Services.CreateScope())
{
    await DbInitializer.InitializeAsync(scope.ServiceProvider);
}

// --- HTTP Pipeline ---
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseAntiforgery();
app.MapStaticAssets();

app.MapRazorComponents<App>()
    .AddAdditionalAssemblies(typeof(Routes).Assembly)
    .AddInteractiveServerRenderMode();

// --- Google Drive sign-in returns here ---
app.MapGet("/google-drive/callback", async (string? state, string? code, IGoogleDriveService drive, CancellationToken cancellationToken) =>
    Results.LocalRedirect(await drive.CompleteConsentAsync(state, code, cancellationToken) ? "/import?drive=connected" : "/import?drive=failed"));

// --- Photos and videos from the imported export ---
app.MapGet("/export-media/{**path}", async (string path, HttpContext http, IExportLibrary library, IAccountLock accountLock) =>
{
    if (await accountLock.IsLockedAsync() || library.FindMedia(path) is not { } file)
        return Results.NotFound();

    // Private photos: no other website may embed them, and no shared cache may keep them.
    http.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
    http.Response.Headers.XContentTypeOptions = "nosniff";
    http.Response.Headers.CacheControl = "private, max-age=86400";
    return Results.File(file, ExportCatalog.GetMediaType(file), enableRangeProcessing: true);
});

app.Run();
