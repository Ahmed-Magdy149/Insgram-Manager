using System.Collections.Concurrent;
using Insgram_Manager.Data;
using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Hubs;
using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Insgram_Manager.Services.Exports;

/// <inheritdoc cref="IBackupService"/>
public sealed class BackupService(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IHubContext<NotificationHub> hub,
    ILogger<BackupService> logger) : IBackupService
{
    private static readonly BackupStatus[] FinishedStatuses = [BackupStatus.Done, BackupStatus.Cancelled];

    private readonly ConcurrentDictionary<int, CancellationTokenSource> _running = new();

    public async Task<IReadOnlyList<BackupRequest>> GetRecentAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.BackupRequests.AsNoTracking().OrderByDescending(r => r.Id).Take(5).ToListAsync(cancellationToken);
    }

    public async Task StartAsync(BackupOptions options, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(options.AccountKey))
            throw new InvalidOperationException("Log in to Instagram first.");

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        if (await context.BackupRequests.AnyAsync(
                r => r.AccountKey == options.AccountKey && !FinishedStatuses.Contains(r.Status), cancellationToken))
            throw new InvalidOperationException("A backup is already in progress for this account. Cancel it first to start another.");

        var request = new BackupRequest
        {
            AccountKey = options.AccountKey,
            Destination = options.Destination,
            DateRange = options.DateRange,
            FollowersOnly = options.FollowersOnly,
            Message = "Starting..."
        };
        context.BackupRequests.Add(request);
        await context.SaveChangesAsync(cancellationToken);
        await NotifyAsync(request);
    }

    public Task ContinueAsync(int id, CancellationToken cancellationToken = default) =>
        UpdateAsync(id, r =>
        {
            if (r.Status is not (BackupStatus.Waiting or BackupStatus.NeedsAttention))
                return;

            // A window is only needed when the hidden browser could not go on alone.
            r.ShowBrowser = r.Status == BackupStatus.NeedsAttention;
            r.Status = r.RequestedAt is null ? BackupStatus.Queued : BackupStatus.Waiting;
            r.NextCheckAt = DateTime.UtcNow;
            r.Message = "Continuing...";
        }, cancellationToken);

    public Task MarkRequestedAsync(int id, CancellationToken cancellationToken = default) =>
        UpdateAsync(id, r =>
        {
            if (r.Status != BackupStatus.NeedsAttention || r.RequestedAt is not null)
                return;

            r.Status = BackupStatus.Waiting;
            r.RequestedAt = r.NextCheckAt = DateTime.UtcNow;
            r.MayBeIncomplete = true;
            r.Message = "Waiting for Instagram to prepare the file.";
        }, cancellationToken);

    public async Task CancelAsync(int id, CancellationToken cancellationToken = default)
    {
        await UpdateAsync(id, r =>
        {
            r.Status = BackupStatus.Cancelled;
            r.CompletedAt = DateTime.UtcNow;
            r.Message = r.RequestedAt is null
                ? null
                : "Stopped here only. Instagram may still prepare the file, and you can cancel it there.";
        }, cancellationToken);

        if (_running.TryRemove(id, out var source))
            await source.CancelAsync();
    }

    public async Task<BackupRequest?> GetDueAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTime.UtcNow;
        return await context.BackupRequests.AsNoTracking()
            .Where(r => (r.Status == BackupStatus.Queued || r.Status == BackupStatus.Waiting) &&
                        (r.NextCheckAt == null || r.NextCheckAt <= now))
            .OrderBy(r => r.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> UpdateAsync(int id, Action<BackupRequest> change, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var request = await context.BackupRequests.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (request is null || FinishedStatuses.Contains(request.Status))
            return false;

        change(request);
        request.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        await NotifyAsync(request);
        return true;
    }

    public async Task RecoverInterruptedAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        // The file can always be fetched again, but nobody knows whether a half-finished request reached Instagram.
        await context.BackupRequests
            .Where(r => r.Status == BackupStatus.Importing)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, BackupStatus.Waiting), cancellationToken);

        const string interrupted = "The app closed while asking Instagram. If Instagram already shows the export, " +
                                   "press \"I requested it myself\". If not, press Try again.";
        await context.BackupRequests
            .Where(r => r.Status == BackupStatus.Requesting)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, BackupStatus.NeedsAttention)
                .SetProperty(r => r.Message, interrupted), cancellationToken);
    }

    public CancellationToken GetCancellationToken(int id) =>
        _running.GetOrAdd(id, _ => new CancellationTokenSource()).Token;

    private async Task NotifyAsync(BackupRequest request)
    {
        logger.LogInformation("Backup {Id}: {Status}. {Message}", request.Id, request.Status, request.Message);
        await hub.Clients.All.SendAsync("BackupChanged", new
        {
            request.Id,
            Status = request.Status.ToString(),
            request.Message
        });
    }
}
