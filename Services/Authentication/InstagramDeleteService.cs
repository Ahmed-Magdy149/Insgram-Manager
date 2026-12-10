using Insgram_Manager.Automation.Instagram;
using Insgram_Manager.Data;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Interfaces.Authentication;
using Insgram_Manager.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace Insgram_Manager.Services.Authentication;

/// <summary>
/// Handles Instagram-side deletion operations using the existing Playwright browser session.
/// Reuses the persistent browser profile (cookies, localStorage) — never creates a new login.
/// Navigates to each account's Instagram profile and performs the unfollow action.
/// </summary>
public sealed class InstagramDeleteService : IInstagramDeleteService
{
    private readonly IApplicationSessionService _sessionService;
    private readonly IBrowserProfileService _profileService;
    private readonly IInstagramBrowserService _browserService;
    private readonly IPendingRequestService _pendingRequestService;
    private readonly IDbContextFactory<Data.ApplicationDbContext> _contextFactory;
    private readonly InstagramProfileActions _profileActions;
    private readonly IDataOverviewService _overview;
    private readonly BrowserAuthOptions _options;
    private readonly ILogger<InstagramDeleteService> _logger;

    public InstagramDeleteService(
        IDbContextFactory<Data.ApplicationDbContext> contextFactory,
        IApplicationSessionService sessionService,
        IBrowserProfileService profileService,
        IInstagramBrowserService browserService,
        IPendingRequestService pendingRequestService,
        InstagramProfileActions profileActions,
        IDataOverviewService overview,
        IOptions<BrowserAuthOptions> options,
        ILogger<InstagramDeleteService> logger)
    {
        _contextFactory = contextFactory;
        _sessionService = sessionService;
        _profileService = profileService;
        _browserService = browserService;
        _pendingRequestService = pendingRequestService;
        _profileActions = profileActions;
        _overview = overview;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<DeleteResult> DeleteSelectedAsync(
        IReadOnlyList<string> usernames,
        IProgress<DeleteProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (usernames.Count == 0)
            return new DeleteResult { Success = false, Error = "No usernames provided." };

        var accountKey = await _sessionService.GetCurrentAccountKeyAsync(cancellationToken);
        if (accountKey is null)
            return new DeleteResult { Success = false, Error = "No active Instagram session." };

        return await ExecuteBatchDeleteAsync(usernames, accountKey, progress, cancellationToken);
    }

    public async Task<DeleteResult> DeleteAllAsync(
        IProgress<DeleteProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var accountKey = await _sessionService.GetCurrentAccountKeyAsync(cancellationToken);
        if (accountKey is null)
            return new DeleteResult { Success = false, Error = "No active Instagram session." };

        var pendingRequests = await _pendingRequestService.GetPendingRequestsAsync();
        var usernames = pendingRequests.Select(p => p.Username).ToList();

        if (usernames.Count == 0)
            return new DeleteResult { Success = true, TotalRequested = 0, Succeeded = 0, Failed = 0, Skipped = 0 };

        return await ExecuteBatchDeleteAsync(usernames, accountKey, progress, cancellationToken);
    }

    public async Task<DeleteItemResult> DeleteSingleAsync(
        string username,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(username))
            return new DeleteItemResult { Username = username, Status = DeleteItemStatus.Failed, Error = "Username is required." };

        var accountKey = await _sessionService.GetCurrentAccountKeyAsync(cancellationToken);
        if (accountKey is null)
            return new DeleteItemResult { Username = username, Status = DeleteItemStatus.Failed, Error = "No active Instagram session." };

        var profileDirectory = _profileService.GetProfileDirectory(accountKey);
        if (profileDirectory is null)
            return new DeleteItemResult { Username = username, Status = DeleteItemStatus.Failed, Error = "No browser profile found." };

        IPage? page = null;
        try
        {
            page = await _browserService.LaunchPersistentContextAsync(profileDirectory, cancellationToken);
            return await UnfollowUserAsync(page, username, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "DeleteSingle failed for {Username}", username);
            return new DeleteItemResult { Username = username, Status = DeleteItemStatus.Failed, Error = ex.Message };
        }
        finally
        {
            if (page is not null)
                await _browserService.CloseAsync(page);
        }
    }

    private async Task<DeleteResult> ExecuteBatchDeleteAsync(
        IReadOnlyList<string> usernames,
        string accountKey,
        IProgress<DeleteProgress>? progress,
        CancellationToken cancellationToken)
    {
        var profileDirectory = _profileService.GetProfileDirectory(accountKey);
        if (profileDirectory is null)
            return new DeleteResult { Success = false, Error = "No browser profile found.", TotalRequested = usernames.Count };

        var items = new List<DeleteItemResult>(usernames.Count);
        var succeeded = 0;
        var failed = 0;
        var skipped = 0;
        var processed = 0;

        IPage? page = null;
        try
        {
            page = await _browserService.LaunchPersistentContextAsync(profileDirectory, cancellationToken);

            await page.GotoAsync(_options.BaseUrl, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.NetworkIdle,
                Timeout = _options.NavigationTimeoutSeconds * 1000f
            });

            var isLoggedIn = await _browserService.IsLoggedInAsync(page, cancellationToken);
            if (!isLoggedIn)
            {
                _logger.LogError("Session is not logged in — cannot perform delete operations");
                return new DeleteResult { Success = false, Error = "Session is not logged in.", TotalRequested = usernames.Count };
            }

            _logger.LogInformation("Starting batch delete of {Count} accounts", usernames.Count);

            foreach (var username in usernames)
            {
                cancellationToken.ThrowIfCancellationRequested();

                progress?.Report(new DeleteProgress
                {
                    Total = usernames.Count,
                    Processed = processed,
                    Succeeded = succeeded,
                    Skipped = skipped,
                    Failed = failed,
                    CurrentUsername = username
                });

                DeleteItemResult item;
                try
                {
                    item = await UnfollowUserAsync(page, username, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to delete {Username}", username);
                    item = new DeleteItemResult { Username = username, Status = DeleteItemStatus.Failed, Error = ex.Message };
                }

                items.Add(item);
                processed++;

                switch (item.Status)
                {
                    case DeleteItemStatus.Deleted:
                        succeeded++;
                        break;
                    case DeleteItemStatus.Skipped:
                    case DeleteItemStatus.AlreadyRemoved:
                    case DeleteItemStatus.Private:
                    case DeleteItemStatus.NotFound:
                        skipped++;
                        break;
                    default:
                        failed++;
                        break;
                }

                progress?.Report(new DeleteProgress
                {
                    Total = usernames.Count,
                    Processed = processed,
                    Succeeded = succeeded,
                    Skipped = skipped,
                    Failed = failed,
                    CurrentUsername = username
                });

                if (item.MustStop)
                {
                    return new DeleteResult
                    {
                        Success = false,
                        TotalRequested = usernames.Count,
                        Succeeded = succeeded,
                        Failed = failed,
                        Skipped = skipped,
                        Items = items,
                        Error = item.Error
                    };
                }

                await page.WaitForTimeoutAsync(1500);
            }

            _logger.LogInformation(
                "Batch delete complete: {Succeeded} deleted, {Skipped} skipped, {Failed} failed out of {Total}",
                succeeded, skipped, failed, usernames.Count);

            return new DeleteResult
            {
                Success = failed == 0,
                TotalRequested = usernames.Count,
                Succeeded = succeeded,
                Failed = failed,
                Skipped = skipped,
                Items = items
            };
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Batch delete was cancelled at {Processed}/{Total}", processed, usernames.Count);
            return new DeleteResult
            {
                Success = false,
                TotalRequested = usernames.Count,
                Succeeded = succeeded,
                Failed = failed,
                Skipped = skipped,
                Items = items,
                Error = "Operation was cancelled."
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Batch delete failed");
            return new DeleteResult
            {
                Success = false,
                TotalRequested = usernames.Count,
                Succeeded = succeeded,
                Failed = failed,
                Skipped = skipped,
                Items = items,
                Error = ex.Message
            };
        }
        finally
        {
            if (page is not null)
                await _browserService.CloseAsync(page);
        }
    }

    private async Task<DeleteItemResult> UnfollowUserAsync(IPage page, string username, CancellationToken cancellationToken)
    {
        var result = await _profileActions.CancelRequestAsync(page, username, cancellationToken);

        if (result.Status is JobItemStatus.Done or JobItemStatus.NotFound or JobItemStatus.Skipped)
            await MarkAsCancelledAsync(username, cancellationToken);

        return new DeleteItemResult
        {
            Username = username,
            Error = result.Note,
            MustStop = result.MustStop,
            Status = result.Status switch
            {
                JobItemStatus.Done => DeleteItemStatus.Deleted,
                JobItemStatus.Skipped => DeleteItemStatus.AlreadyRemoved,
                JobItemStatus.NotFound => DeleteItemStatus.NotFound,
                _ => DeleteItemStatus.Failed
            }
        };
    }

    private async Task MarkAsCancelledAsync(string username, CancellationToken cancellationToken)
    {
        await using var context = await GetDbContextAsync();
        var relationship = await context.InstagramRelationships
            .FirstOrDefaultAsync(r => r.Username == username && r.RelationshipType == RelationshipType.PendingRequests, cancellationToken);

        if (relationship is not null)
        {
            relationship.IsCancelled = true;
            relationship.CancelledAt = DateTime.UtcNow;
            relationship.UpdatedAt = DateTime.UtcNow;
            await context.SaveChangesAsync(cancellationToken);
            _overview.Invalidate();
            _logger.LogInformation("Marked {Username} as cancelled in database (Id={Id})", username, relationship.Id);
        }
        else
        {
            _logger.LogWarning("Could not find relationship record for {Username} with PendingRequests type in database", username);
        }
    }

    private async Task<Data.ApplicationDbContext> GetDbContextAsync()
    {
        return await _contextFactory.CreateDbContextAsync();
    }
}
