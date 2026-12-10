using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Insgram_Manager.Services;

/// <summary>
/// Dashboard service that aggregates statistics from the database.
/// Reads account counts, relationship breakdowns, and import history.
/// All queries are async and use AsNoTracking for read-only performance.
/// </summary>
public sealed class DashboardService : IDashboardService
{
    private readonly IDbContextFactory<Data.ApplicationDbContext> _contextFactory;
    private readonly ILogger<DashboardService> _logger;

    public DashboardService(
        IDbContextFactory<Data.ApplicationDbContext> contextFactory,
        ILogger<DashboardService> logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    public async Task<IReadOnlyList<ImportHistoryItem>> GetImportHistoryAsync(int maxRecords = 10)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var records = await context.ImportRecords
            .AsNoTracking()
            .OrderByDescending(r => r.StartedAt)
            .Take(maxRecords)
            .Select(r => new ImportHistoryItem
            {
                SessionId = r.SessionId,
                FileName = r.FileName,
                StartedAt = r.StartedAt,
                CompletedAt = r.CompletedAt,
                Status = r.Status,
                TotalRecords = r.TotalRecords,
                ImportedRecords = r.ImportedRecords,
                AccountCount = r.AccountCount,
                RelationshipCount = r.RelationshipCount,
                ErrorMessage = r.ErrorMessage
            })
            .ToListAsync();

        return records;
    }
}
