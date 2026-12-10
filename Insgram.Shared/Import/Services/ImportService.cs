using Insgram_Manager.Domain.Entities;
using Insgram_Manager.Domain.Enums;
using Insgram_Manager.Events;
using Insgram_Manager.Import.Factories;
using Insgram_Manager.Import.Interfaces;
using Insgram_Manager.Import.Models;
using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Infrastructure;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Options;
using Insgram_Manager.Repositories.Interfaces;
using Insgram_Manager.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Insgram_Manager.Import.Services;

/// <summary>
/// Import service that orchestrates the full import pipeline:
/// ZIP validation → extraction → file detection → HTML parsing → DTO conversion → validation → SQLite persistence.
/// Runs asynchronously with real-time progress updates via SignalR.
/// </summary>
public sealed class ImportService : IImportService
{
    // The folder watcher, a backup and the Import page can all start an import. Two at once could store people twice.
    internal static readonly SemaphoreSlim ImportLock = new(1, 1);

    private readonly IZipExtractionService _zipService;
    private readonly IFileSystemService _fileSystemService;
    private readonly IImportParserFactory _parserFactory;
    private readonly IImportProgressService _progressService;
    private readonly IExportLibrary _library;
    private readonly IDbContextFactory<Data.ApplicationDbContext> _contextFactory;
    private readonly IOptions<ImportOptions> _importOptions;
    private readonly ILogger<ImportService> _logger;

    private static readonly string[] SupportedHtmlPatterns = ["*.html", "*.htm"];

    private static readonly RelationshipType[] CompleteLists =
        [RelationshipType.Followers, RelationshipType.Following, RelationshipType.PendingRequests, RelationshipType.Blocked];

    // Small lists that simply mirror the newest export. Losing a name here never counts as someone leaving.
    private static readonly RelationshipType[] MirroredLists =
        [RelationshipType.CloseFriends, RelationshipType.Favorites, RelationshipType.RemovedSuggestions];

    public ImportService(
        IZipExtractionService zipService,
        IFileSystemService fileSystemService,
        IImportParserFactory parserFactory,
        IImportProgressService progressService,
        IExportLibrary library,
        IDbContextFactory<Data.ApplicationDbContext> contextFactory,
        IOptions<ImportOptions> importOptions,
        ILogger<ImportService> logger)
    {
        _zipService = zipService;
        _fileSystemService = fileSystemService;
        _parserFactory = parserFactory;
        _progressService = progressService;
        _library = library;
        _contextFactory = contextFactory;
        _importOptions = importOptions;
        _logger = logger;
    }

    public async Task<ImportResult> ImportAsync(ImportRequest request)
    {
        await ImportLock.WaitAsync();
        try
        {
            return await RunImportAsync(request);
        }
        finally
        {
            ImportLock.Release();
        }
    }

    private async Task<ImportResult> RunImportAsync(ImportRequest request)
    {
        var sessionId = Guid.NewGuid().ToString("N");
        var statistics = new ImportStatistics();
        var errors = new List<string>();
        string? tempZipPath = null;
        string? extractionPath = null;

        try
        {
            await _progressService.NotifyStartedAsync(sessionId, request.FileName);

            _logger.LogInformation("Starting import session {SessionId} for file {FileName}", sessionId, request.FileName);

            // Step 1: Save uploaded stream to temp file
            tempZipPath = await SaveStreamToTempFileAsync(request);
            _logger.LogDebug("Saved uploaded file to: {Path}", tempZipPath);

            // Step 2: Validate ZIP
            if (!await _zipService.IsValidZipAsync(tempZipPath))
            {
                errors.Add("The uploaded file is not a valid ZIP archive.");
                await _progressService.NotifyFailedAsync(sessionId, "Invalid ZIP archive.");
                return BuildResult(false, 0, 0, 0, errors, sessionId);
            }

            // Step 3: Extract only the follower/following lists. Full exports can hold gigabytes of media.
            var extraction = await _zipService.ExtractMatchingToTempAsync(tempZipPath, HtmlImportParser.IsRelationshipFile);
            extractionPath = extraction.DirectoryPath;

            // Step 4: Detect supported HTML files
            var htmlFiles = DetectHtmlFiles(extractionPath);
            _logger.LogInformation("Detected {Count} relationship files in the archive", htmlFiles.Count);

            // Step 5: Copy media, history and activity
            await _progressService.NotifyProgressAsync(sessionId, statistics, ImportSessionStatus.BuildingLibrary);
            var library = await _library.UpdateAsync([tempZipPath, .. request.OtherParts], request.IsPartial);

            if (htmlFiles.Count == 0 && library.Groups.Count == 0)
            {
                errors.Add("This file has no Instagram data the app can read. Export again with the format set to HTML.");
                await _progressService.NotifyFailedAsync(sessionId, errors[0]);
                await SaveFailedImportRecordAsync(sessionId, request.FileName, new InvalidDataException(errors[0]));
                return BuildResult(false, 0, 0, 0, errors, sessionId);
            }

            statistics.TotalRecords = htmlFiles.Count;
            await _progressService.NotifyProgressAsync(sessionId, statistics, ImportSessionStatus.Parsing);

            // Step 6: Parse each HTML file
            var allProfiles = new List<InstagramProfileModel>();
            var allRelationships = new List<InstagramRelationshipModel>();

            foreach (var htmlFile in htmlFiles)
            {
                var parser = _parserFactory.GetParser(ImportFormat.Html);
                if (parser is null)
                {
                    errors.Add($"No parser available for HTML format.");
                    statistics.FailedRecords++;
                    continue;
                }

                await using var fileStream = File.OpenRead(htmlFile);
                var parseRequest = new ImportRequest
                {
                    FileName = Path.GetFileName(htmlFile),
                    FileStream = fileStream,
                    Format = ImportFormat.Html
                };

                var parseResult = await parser.ParseAsync(parseRequest);

                if (parseResult.Success)
                {
                    // Convert parsed DTOs to domain entities
                    allProfiles.AddRange(parseResult.Profiles);
                    allRelationships.AddRange(parseResult.Relationships);
                    statistics.ImportedRecords += parseResult.ImportedRecords;
                }
                else
                {
                    statistics.FailedRecords++;
                    errors.AddRange(parseResult.Errors);
                }

                await _progressService.NotifyProgressAsync(sessionId, statistics, ImportSessionStatus.Processing);
            }

            // Step 7: Save to SQLite
            var changes = new List<ListChange>();
            var savedCount = await SaveToDatabaseAsync(allProfiles, allRelationships, sessionId, extraction.ExportedAt, request, changes, errors);
            errors.AddRange(library.Warnings);
            _logger.LogInformation("Saved {Count} accounts and {RelationshipCount} relationships to database",
                savedCount.accountCount, savedCount.relationshipCount);

            // Step 8: Save import record for dashboard history
            await SaveImportRecordAsync(sessionId, request.FileName, statistics, savedCount, errors);
            await SaveSummaryAsync(request.FileName, changes, library, errors);

            // Step 9: Complete
            await _progressService.NotifyCompletedAsync(sessionId, statistics);

            _logger.LogInformation("Import session {SessionId} completed: {Imported}/{Total} records",
                sessionId, statistics.ImportedRecords, statistics.TotalRecords);

            return BuildResult(
                success: errors.Count == 0,
                totalRecords: statistics.TotalRecords,
                importedRecords: savedCount.accountCount + savedCount.relationshipCount,
                skippedRecords: statistics.SkippedRecords,
                errors: errors,
                sessionId: sessionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Import session {SessionId} failed", sessionId);
            errors.Add($"Import failed: {ex.Message}");
            await _progressService.NotifyFailedAsync(sessionId, ex.Message);
            try
            {
                await SaveFailedImportRecordAsync(sessionId, request.FileName, ex);
            }
            catch (Exception recordEx)
            {
                _logger.LogError(recordEx, "Failed to save failed-import record for session {SessionId}", sessionId);
            }
            return BuildResult(false, statistics.TotalRecords, statistics.ImportedRecords, statistics.SkippedRecords, errors, sessionId);
        }
        finally
        {
            await CleanupAsync(tempZipPath, extractionPath);
        }
    }

    private async Task SaveSummaryAsync(string fileName, List<ListChange> changes, LibraryUpdate library, List<string> errors)
    {
        // Adding the same file again changes nothing, so keep showing what it brought the first time.
        if (_library.Index.LastImport is { } previous && previous.FileName == fileName)
        {
            changes = changes
                .Select(c => previous.Lists.FirstOrDefault(p => p.Type == c.Type) is { } first
                    ? c with { Added = c.Added + first.Added, Removed = c.Removed + first.Removed }
                    : c)
                .ToList();
        }

        IEnumerable<string> groups = library.Groups;
        if (changes.Count > 0)
            groups = groups.Append(ExportCatalog.PeopleGroup).Distinct();

        await _library.SaveSummaryAsync(new ImportSummary
        {
            FileName = fileName,
            ImportedAt = DateTime.UtcNow,
            Lists = changes,
            Groups = [.. groups],
            Warnings = [.. errors]
        });
    }

    private async Task<string> SaveStreamToTempFileAsync(ImportRequest request)
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"InsgramManager_Upload_{Guid.NewGuid():N}.zip");

        if (request.FileStream is not null)
        {
            using var fileStream = File.Create(tempPath);
            await request.FileStream.CopyToAsync(fileStream);
        }

        return tempPath;
    }

    private List<string> DetectHtmlFiles(string extractionPath)
    {
        var files = new List<string>();

        foreach (var pattern in SupportedHtmlPatterns)
        {
            files.AddRange(Directory.GetFiles(extractionPath, pattern, SearchOption.AllDirectories));
        }

        return files.Distinct().ToList();
    }

    private async Task<(int accountCount, int relationshipCount)> SaveToDatabaseAsync(
        List<InstagramProfileModel> profiles,
        List<InstagramRelationshipModel> relationships,
        string sessionId,
        DateTime exportedAt,
        ImportRequest request,
        List<ListChange> changes,
        List<string> errors)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();

        var savedCount = 0;
        var skipDuplicates = _importOptions.Value.SkipDuplicates;

        try
        {
            foreach (var profile in profiles)
            {
                if (string.IsNullOrWhiteSpace(profile.Username))
                    continue;

                var normalizedUsername = Normalize(profile.Username, 256);
                var normalizedFullName = Normalize(profile.FullName, 512);
                var normalizedBiography = Normalize(profile.Biography, 4096);
                var normalizedProfilePictureUrl = Normalize(profile.ProfilePictureUrl, 2048);

                if (skipDuplicates)
                {
                    var existing = await context.InstagramAccounts
                        .FirstOrDefaultAsync(a => a.Username == normalizedUsername);

                    if (existing is not null)
                    {
                        existing.FullName = normalizedFullName;
                        existing.Biography = normalizedBiography;
                        existing.ProfilePictureUrl = normalizedProfilePictureUrl;
                        existing.FollowerCount = profile.FollowerCount;
                        existing.FollowingCount = profile.FollowingCount;
                        existing.PostCount = profile.PostCount;
                        existing.IsVerified = profile.IsVerified;
                        existing.IsPrivate = profile.IsPrivate;
                        existing.SourceFileName = profile.Username;
                        existing.ImportSessionId = sessionId;
                        existing.UpdatedAt = DateTime.UtcNow;
                        savedCount++;
                        continue;
                    }
                }

                var account = new InstagramAccount
                {
                    Username = normalizedUsername,
                    FullName = normalizedFullName,
                    Biography = normalizedBiography,
                    ProfilePictureUrl = normalizedProfilePictureUrl,
                    FollowerCount = profile.FollowerCount,
                    FollowingCount = profile.FollowingCount,
                    PostCount = profile.PostCount,
                    IsVerified = profile.IsVerified,
                    IsPrivate = profile.IsPrivate,
                    SourceFileName = profile.Username,
                    ImportSessionId = sessionId
                };

                context.InstagramAccounts.Add(account);
                savedCount++;
            }

            var relationshipCount = await SyncRelationshipsAsync(context, relationships, sessionId, exportedAt, request, changes, errors);

            await context.SaveChangesAsync();
            await transaction.CommitAsync();

            _logger.LogInformation(
                "Import summary for session {SessionId}: {AccountCount} accounts, {RelationshipCount} relationships saved",
                sessionId, savedCount, relationshipCount);

            return (savedCount, relationshipCount);
        }
        catch (DbUpdateException ex)
        {
            await transaction.RollbackAsync();
            _logger.LogError(ex, "Database save failed for import session {SessionId}. Inner exception: {InnerMessage}",
                sessionId, ex.InnerException?.Message ?? ex.Message);
            throw new InvalidOperationException(
                $"Import database save failed: {ex.InnerException?.Message ?? ex.Message}",
                ex);
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    /// <summary>
    /// Makes the stored lists match the export: adds new people, refreshes existing ones,
    /// and marks people who are no longer in a list as removed.
    /// </summary>
    private async Task<int> SyncRelationshipsAsync(
        Data.ApplicationDbContext context,
        List<InstagramRelationshipModel> relationships,
        string sessionId,
        DateTime exportedAt,
        ImportRequest request,
        List<ListChange> changes,
        List<string> errors)
    {
        var now = DateTime.UtcNow;
        var count = 0;

        // ZIP timestamps carry no time zone, so a change made within a day of the export is treated as newer than it.
        var exportIsNewerThan = exportedAt.AddDays(-1);

        foreach (var group in relationships.GroupBy(r => r.RelationshipType))
        {
            var incoming = group
                .Where(r => !string.IsNullOrWhiteSpace(r.Username))
                .DistinctBy(r => r.Username.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(r => r.Username.Trim(), StringComparer.OrdinalIgnoreCase);

            var stored = await context.InstagramRelationships
                .IgnoreQueryFilters()
                .Where(r => r.RelationshipType == group.Key)
                .ToListAsync();

            var storedByName = stored
                .GroupBy(r => r.Username, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderBy(r => r.RemovedAt.HasValue).First(), StringComparer.OrdinalIgnoreCase);

            var added = 0;
            foreach (var (username, model) in incoming)
            {
                count++;

                if (!storedByName.TryGetValue(username, out var row))
                {
                    context.InstagramRelationships.Add(new InstagramRelationship
                    {
                        Username = Normalize(username, 256)!,
                        FullName = Normalize(model.FullName, 512),
                        ProfileUrl = Normalize(model.ProfileUrl, 2048),
                        RelationshipType = group.Key,
                        SourceFileName = Normalize(model.ProfileUrl, 512),
                        ImportSessionId = sessionId,
                        FollowDate = model.FollowDate
                    });
                    added++;
                    continue;
                }

                row.FullName = Normalize(model.FullName, 512) ?? row.FullName;
                row.ProfileUrl = Normalize(model.ProfileUrl, 2048);
                row.ImportSessionId = sessionId;
                row.FollowDate = model.FollowDate ?? row.FollowDate;
                row.UpdatedAt = now;

                if (row.RemovedAt < exportIsNewerThan)
                {
                    row.RemovedAt = null;
                    added++;
                }

                if (row.IsCancelled && row.CancelledAt < exportIsNewerThan)
                {
                    row.IsCancelled = false;
                    row.CancelledAt = null;
                }
            }

            changes.Add(new ListChange(group.Key, incoming.Count, added, 0));

            // The other lists are histories that Instagram trims, so a missing name means nothing there.
            if (request.IsPartial || (!CompleteLists.Contains(group.Key) && !MirroredLists.Contains(group.Key)))
                continue;

            var active = stored.Where(r => r.RemovedAt is null && !r.IsCancelled).ToList();
            var missing = active.Where(r => !incoming.ContainsKey(r.Username)).ToList();

            // An export limited to a date range holds only part of the list. Never read that as a mass unfollow.
            if (CompleteLists.Contains(group.Key) && !request.AllowLargeRemovals && active.Count >= 50 && missing.Count > active.Count * 0.4)
            {
                errors.Add($"The {group.Key} list has only {incoming.Count} people, but {active.Count} were stored. " +
                           "Nobody was marked as removed. Export again with Date range = All time, or tick the box on the Import page if your list really shrank.");
                continue;
            }

            foreach (var row in missing)
            {
                row.RemovedAt = now;
                row.UpdatedAt = now;
            }

            changes[^1] = changes[^1] with { Removed = missing.Count };
        }

        return count;
    }

    private async Task SaveImportRecordAsync(
        string sessionId,
        string fileName,
        ImportStatistics statistics,
        (int accountCount, int relationshipCount) savedCount,
        List<string> errors)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var record = new ImportRecord
        {
            SessionId = sessionId,
            FileName = Normalize(fileName, 512) ?? fileName,
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
            Status = errors.Count == 0 ? "Completed" : "CompletedWithErrors",
            TotalRecords = statistics.TotalRecords,
            ImportedRecords = savedCount.accountCount + savedCount.relationshipCount,
            SkippedRecords = statistics.SkippedRecords,
            FailedRecords = statistics.FailedRecords,
            AccountCount = savedCount.accountCount,
            RelationshipCount = savedCount.relationshipCount,
            ErrorMessage = errors.Count > 0 ? Normalize(string.Join("; ", errors), 4096) : null
        };

        context.ImportRecords.Add(record);
        await context.SaveChangesAsync();
    }

    private async Task SaveFailedImportRecordAsync(
        string sessionId,
        string fileName,
        Exception exception)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var record = new ImportRecord
        {
            SessionId = sessionId,
            FileName = Normalize(fileName, 512) ?? fileName,
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
            Status = "Failed",
            ErrorMessage = Normalize(exception.InnerException?.Message ?? exception.Message, 4096)
        };

        context.ImportRecords.Add(record);
        await context.SaveChangesAsync();
    }

    private async Task CleanupAsync(params string?[] paths)
    {
        foreach (var path in paths.OfType<string>())
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
                else if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to cleanup path: {Path}", path);
            }
        }

        await Task.CompletedTask;
    }

    private static ImportResult BuildResult(bool success, int totalRecords, int importedRecords, int skippedRecords, List<string> errors, string sessionId)
    {
        return new ImportResult
        {
            Success = success,
            TotalRecords = totalRecords,
            ImportedRecords = importedRecords,
            SkippedRecords = skippedRecords,
            Errors = errors.AsReadOnly(),
            Message = success
                ? $"Import completed successfully. Session: {sessionId}"
                : $"Import completed with {errors.Count} error(s). Session: {sessionId}"
        };
    }

    private static string? Normalize(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
