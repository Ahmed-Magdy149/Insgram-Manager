using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Insgram_Manager.Data;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Options;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Insgram_Manager.Services.Exports;

/// <inheritdoc cref="IGoogleDriveService"/>
public sealed partial class GoogleDriveService(
    IHttpClientFactory httpClientFactory,
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IDataProtectionProvider protectionProvider,
    IOptions<GoogleDriveOptions> options,
    ILogger<GoogleDriveService> logger) : IGoogleDriveService
{
    private const string ClientIdKey = "GoogleDrive.ClientId";
    private const string ClientSecretKey = "GoogleDrive.ClientSecret";
    private const string RefreshTokenKey = "GoogleDrive.RefreshToken";

    // Instagram creates the files, so the narrower "only files made by this app" permission cannot see them.
    private const string Scope = "https://www.googleapis.com/auth/drive.readonly";

    private static readonly TimeSpan ConsentLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan UploadSettleTime = TimeSpan.FromMinutes(2);

    private readonly GoogleDriveOptions _options = options.Value;
    private readonly IDataProtector _protector = protectionProvider.CreateProtector("Insgram.GoogleDrive");
    private readonly ConcurrentDictionary<string, PendingConsent> _consents = new();
    private (string Token, DateTime ExpiresAt)? _access;

    public async Task<bool> IsConfiguredAsync(CancellationToken cancellationToken = default) =>
        await ReadAsync(ClientIdKey, cancellationToken) is not null && await ReadSecretAsync(ClientSecretKey, cancellationToken) is not null;

    public async Task<bool> IsConnectedAsync(CancellationToken cancellationToken = default) =>
        await ReadSecretAsync(RefreshTokenKey, cancellationToken) is not null;

    public async Task SaveClientAsync(string clientId, string clientSecret, CancellationToken cancellationToken = default)
    {
        clientId = clientId.Trim();
        clientSecret = clientSecret.Trim();
        if (!clientId.EndsWith(".apps.googleusercontent.com", StringComparison.OrdinalIgnoreCase) || clientSecret.Length == 0)
            throw new ArgumentException("Enter the Client ID, which ends with .apps.googleusercontent.com, and the Client secret.");

        await WriteAsync(ClientIdKey, clientId, cancellationToken);
        await WriteAsync(ClientSecretKey, _protector.Protect(clientSecret), cancellationToken);

        // A permission belongs to the client it was given to.
        await WriteAsync(RefreshTokenKey, null, cancellationToken);
        _access = null;
    }

    public async Task<string> CreateConsentUrlAsync(string redirectUri, CancellationToken cancellationToken = default)
    {
        var clientId = await ReadAsync(ClientIdKey, cancellationToken)
            ?? throw new InvalidOperationException("Enter the Google Client ID and secret first.");

        foreach (var old in _consents.Where(c => c.Value.ExpiresAt < DateTime.UtcNow).ToList())
            _consents.TryRemove(old.Key, out _);

        var state = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        _consents[state] = new PendingConsent(verifier, redirectUri, DateTime.UtcNow + ConsentLifetime);

        return QueryHelpers.AddQueryString(_options.ConsentUrl, new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = Scope,
            ["access_type"] = "offline",
            ["prompt"] = "consent",
            ["state"] = state,
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256"
        });
    }

    public async Task<bool> CompleteConsentAsync(string? state, string? code, CancellationToken cancellationToken = default)
    {
        // Only an answer to a question this app asked is accepted, and only once.
        if (string.IsNullOrEmpty(state) || string.IsNullOrEmpty(code) ||
            !_consents.TryRemove(state, out var consent) || consent.ExpiresAt < DateTime.UtcNow)
            return false;

        var token = await RequestTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = consent.Verifier,
            ["redirect_uri"] = consent.RedirectUri
        }, cancellationToken);

        if (token?.RefreshToken is null || token.Scope?.Split(' ').Contains(Scope) != true)
            return false;

        await WriteAsync(RefreshTokenKey, _protector.Protect(token.RefreshToken), cancellationToken);
        Remember(token);
        return true;
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        var refreshToken = await ReadSecretAsync(RefreshTokenKey, cancellationToken);
        await WriteAsync(RefreshTokenKey, null, cancellationToken);
        _access = null;

        if (refreshToken is null)
            return;

        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refreshToken });
            using var response = await CreateClient().PostAsync(_options.RevokeUrl, content, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Google could not be reached to withdraw the Drive permission");
        }
    }

    public async Task<string?> TryDownloadExportAsync(
        string accountKey, DateTime createdAfter, string folder, CancellationToken cancellationToken = default)
    {
        var since = DateTime.SpecifyKind(createdAfter, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ss");

        // Instagram may save one ZIP file or a folder with separate pages, so look for both.
        var found = await ListAsync(
            $"trashed = false and createdTime > '{since}' and " +
            "(name = 'following.html' or name = 'followers_1.html' or (name contains 'instagram' and mimeType contains 'zip'))",
            cancellationToken);

        foreach (var file in found.Where(f => f.CreatedTime <= DateTimeOffset.UtcNow - UploadSettleTime))
        {
            if (!await BelongsToAsync(file, accountKey, cancellationToken))
                continue;

            if (!file.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            {
                var zipPath = Path.Combine(folder, Path.GetFileName(file.Name));
                await DownloadAsync(file.Id, zipPath, cancellationToken);
                return zipPath;
            }

            if (file.Parents is not [var parent, ..])
                continue;

            var pages = (await ListAsync($"trashed = false and '{parent}' in parents", cancellationToken))
                .Where(p => HtmlImportParser.IsRelationshipFile(p.Name))
                .ToList();

            // Wait until Instagram has stopped adding pages, so a half-written export is never imported.
            if (pages.Any(p => p.CreatedTime > DateTimeOffset.UtcNow - UploadSettleTime))
                return null;

            return await SaveAsZipAsync(pages, folder, accountKey, cancellationToken);
        }

        return null;
    }

    private async Task<string> SaveAsZipAsync(List<DriveFile> pages, string folder, string accountKey, CancellationToken cancellationToken)
    {
        var exportedAt = pages.Max(p => p.CreatedTime);
        var owner = UsernameRegex().IsMatch(accountKey) ? accountKey : "export";
        var path = Path.Combine(folder, $"instagram-{owner}-{exportedAt:yyyy-MM-dd-HHmm}-drive.zip");

        await using var archive = await ZipFile.OpenAsync(path, ZipArchiveMode.Create, cancellationToken);
        foreach (var page in pages)
        {
            var entry = archive.CreateEntry($"connections/followers_and_following/{Path.GetFileName(page.Name)}");
            entry.LastWriteTime = exportedAt;

            await using var target = await entry.OpenAsync(cancellationToken);
            await CopyAsync(page.Id, target, cancellationToken);
        }

        return path;
    }

    /// <summary>One Drive can hold exports of several Instagram accounts. The folder or file name tells them apart.</summary>
    private async Task<bool> BelongsToAsync(DriveFile file, string accountKey, CancellationToken cancellationToken)
    {
        // An email or phone login says nothing about the username in the folder name.
        if (!UsernameRegex().IsMatch(accountKey))
            return true;

        var current = file;
        for (var level = 0; level < 5; level++)
        {
            if (current.Name.StartsWith("instagram-", StringComparison.OrdinalIgnoreCase))
                return current.Name.StartsWith($"instagram-{accountKey}-", StringComparison.OrdinalIgnoreCase);

            if (current.Parents is not [var parent, ..])
                break;

            using var response = await SendAsync($"files/{Uri.EscapeDataString(parent)}?fields=id,name,createdTime,parents", cancellationToken);
            current = (await response.Content.ReadFromJsonAsync<DriveFile>(cancellationToken))!;
        }

        return true;
    }

    private async Task<List<DriveFile>> ListAsync(string query, CancellationToken cancellationToken)
    {
        var url = QueryHelpers.AddQueryString("files", new Dictionary<string, string?>
        {
            ["q"] = query,
            ["orderBy"] = "createdTime desc",
            ["pageSize"] = "100",
            ["fields"] = "files(id,name,createdTime,parents)"
        });

        using var response = await SendAsync(url, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<DriveFileList>(cancellationToken))?.Files ?? [];
    }

    private async Task DownloadAsync(string fileId, string path, CancellationToken cancellationToken)
    {
        await using var target = File.Create(path);
        await CopyAsync(fileId, target, cancellationToken);
    }

    private async Task CopyAsync(string fileId, Stream target, CancellationToken cancellationToken)
    {
        using var response = await SendAsync($"files/{Uri.EscapeDataString(fileId)}?alt=media", cancellationToken);
        await response.Content.CopyToAsync(target, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{_options.ApiUrl}/{path}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetAccessTokenAsync(cancellationToken));

            var response = await CreateClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                response.Dispose();
                _access = null;
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                // The body explains the cause, for example that the Drive API is switched off in the Google project.
                var reason = await response.Content.ReadAsStringAsync(cancellationToken);
                logger.LogWarning("Google Drive answered {Status}: {Reason}", (int)response.StatusCode, reason);
                response.Dispose();
                throw new HttpRequestException($"Google Drive answered with error {(int)response.StatusCode}.", null, response.StatusCode);
            }

            return response;
        }
    }

    private async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (_access is { } access && access.ExpiresAt > DateTime.UtcNow)
            return access.Token;

        var refreshToken = await ReadSecretAsync(RefreshTokenKey, cancellationToken) ?? throw new GoogleDriveDisconnectedException();
        var token = await RequestTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken
        }, cancellationToken);

        if (token?.AccessToken is null)
        {
            await WriteAsync(RefreshTokenKey, null, cancellationToken);
            throw new GoogleDriveDisconnectedException();
        }

        Remember(token);
        return token.AccessToken;
    }

    /// <summary>Returns null when Google refuses. Throws when Google cannot be reached or is having trouble.</summary>
    private async Task<TokenResponse?> RequestTokenAsync(Dictionary<string, string> values, CancellationToken cancellationToken)
    {
        values["client_id"] = await ReadAsync(ClientIdKey, cancellationToken) ?? throw new GoogleDriveDisconnectedException();
        values["client_secret"] = await ReadSecretAsync(ClientSecretKey, cancellationToken) ?? throw new GoogleDriveDisconnectedException();

        using var content = new FormUrlEncodedContent(values);
        using var response = await CreateClient().PostAsync(_options.TokenUrl, content, cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
        {
            var error = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);
            logger.LogWarning("Google refused the Drive connection: {Error} {Description}", error?.Error, error?.ErrorDescription);
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);
    }

    private void Remember(TokenResponse token) =>
        _access = (token.AccessToken!, DateTime.UtcNow.AddSeconds(token.ExpiresIn - 60));

    private HttpClient CreateClient()
    {
        var client = httpClientFactory.CreateClient(nameof(GoogleDriveService));
        client.Timeout = TimeSpan.FromMinutes(30);
        return client;
    }

    private async Task<string?> ReadAsync(string key, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.Settings.Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<string?> ReadSecretAsync(string key, CancellationToken cancellationToken)
    {
        var value = await ReadAsync(key, cancellationToken);
        if (value is null)
            return null;

        try
        {
            return _protector.Unprotect(value);
        }
        catch (CryptographicException)
        {
            // The database came from another computer, whose key is not here.
            return null;
        }
    }

    private async Task WriteAsync(string key, string? value, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var setting = await context.Settings.FirstOrDefaultAsync(s => s.Key == key, cancellationToken);
        if (setting is null)
            context.Settings.Add(setting = new Setting { Key = key });

        setting.Value = value;
        setting.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
    }

    [GeneratedRegex(@"^(?!\d+$)[A-Za-z0-9._]{1,30}$")]
    private static partial Regex UsernameRegex();

    private sealed record PendingConsent(string Verifier, string RedirectUri, DateTime ExpiresAt);

    private sealed record DriveFileList(List<DriveFile> Files);

    private sealed record DriveFile(string Id, string Name, DateTimeOffset CreatedTime, List<string>? Parents);

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("scope")] string? Scope,
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("error_description")] string? ErrorDescription);
}
