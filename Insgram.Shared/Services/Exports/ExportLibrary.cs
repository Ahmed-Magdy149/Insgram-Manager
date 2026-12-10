using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Options;
using Microsoft.Extensions.Options;

namespace Insgram_Manager.Services.Exports;

/// <inheritdoc cref="IExportLibrary"/>
public sealed class ExportLibrary : IExportLibrary
{
    private const long SpareDiskBytes = 500L * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly ILogger<ExportLibrary> _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly string _root;
    private readonly string _mediaRoot;
    private volatile ExportLibraryIndex _index;

    public ExportLibrary(IOptions<ImportOptions> options, ILogger<ExportLibrary> logger)
    {
        _logger = logger;

        // Outside the project folder, so private photos and history can never be committed or published with the code.
        _root = Path.GetFullPath(string.IsNullOrWhiteSpace(options.Value.LibraryFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InsgramManager", "ExportLibrary")
            : options.Value.LibraryFolder);
        _mediaRoot = Path.Combine(_root, "media");
        _index = LoadIndex();
    }

    private string IndexPath => Path.Combine(_root, "index.json");

    public ExportLibraryIndex Index => _index;

    public async Task<LibraryUpdate> UpdateAsync(IReadOnlyList<string> archivePaths, bool isPartial, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() => Update(archivePaths, isPartial, cancellationToken), cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SaveSummaryAsync(ImportSummary summary, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            SaveIndex(_index with { LastImport = summary });
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<ExportRecord>> GetRecordsAsync(string key, CancellationToken cancellationToken = default)
    {
        // Only known keys become file names.
        var section = _index.Sections.FirstOrDefault(s => s.Key == key);
        if (section is null || !File.Exists(GetSectionPath(section.Key)))
            return [];

        await using var stream = File.OpenRead(GetSectionPath(section.Key));
        return await JsonSerializer.DeserializeAsync<List<ExportRecord>>(stream, Json, cancellationToken) ?? [];
    }

    // Next to the library, so moving a large one takes no time and no extra space.
    public string ArchiveRoot => Path.Combine(Path.GetDirectoryName(_root)!, "OldData");

    public async Task MoveToAsync(string folder, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            _index = new();
            if (!Directory.Exists(_root))
                return;

            // A photo that a page is still showing keeps its folder busy for a moment.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.Move(_root, Path.Combine(folder, "ExportLibrary"));
                    return;
                }
                catch (IOException) when (attempt < 10)
                {
                    await Task.Delay(500, cancellationToken);
                }
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public string? FindMedia(string relativePath)
    {
        var path = GetMediaTarget(relativePath);
        return path is not null && File.Exists(path) ? path : null;
    }

    private LibraryUpdate Update(IReadOnlyList<string> archivePaths, bool isPartial, CancellationToken cancellationToken)
    {
        var archives = new List<ZipArchive>();
        try
        {
            foreach (var path in archivePaths)
                archives.Add(ZipFile.OpenRead(path));

            var entries = archives.SelectMany(a => a.Entries).Where(e => e.Name.Length > 0).ToList();
            var warnings = new List<string>();
            Directory.CreateDirectory(Path.Combine(_root, "sections"));
            ExtractMedia(entries, warnings, cancellationToken);

            var sections = _index.Sections.ToDictionary(s => s.Key);
            var groups = new HashSet<string>();

            var pages = entries
                .Select(e => (Entry: e, Section: ExportCatalog.Describe(e.FullName)))
                .Where(p => p.Section is not null)
                .GroupBy(p => p.Section!.Key);

            foreach (var page in pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var section = page.First().Section!;
                groups.Add(section.Group);

                // A file limited to some dates must not hide older entries that are already here.
                if (isPartial && sections.ContainsKey(section.Key))
                    continue;

                try
                {
                    var records = ReadRecords(SelectFiles(section, page.Select(p => p.Entry)));
                    if (records.Count == 0)
                    {
                        sections.Remove(section.Key);
                        continue;
                    }

                    WriteJson(GetSectionPath(section.Key), records);
                    sections[section.Key] = section with { Count = records.Count };
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    _logger.LogError(ex, "Could not read export page {Key}", section.Key);
                    warnings.Add($"\"{section.Label}\" could not be read.");
                }
            }

            SaveIndex(_index with { Sections = [.. sections.Values] });
            _logger.LogInformation("Export library updated: {Count} pages", sections.Count);
            return new LibraryUpdate([.. groups], warnings);
        }
        finally
        {
            archives.ForEach(a => a.Dispose());
        }
    }

    // Newer exports describe the same posts twice, in posts.html and posts_1.html. The numbered one has the captions.
    private static List<ZipArchiveEntry> SelectFiles(ExportSection section, IEnumerable<ZipArchiveEntry> entries)
    {
        var files = entries.OrderBy(e => e.Name.Length).ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
        if (section.Group != ExportCatalog.MediaGroup)
            return files;

        var numbered = files.Where(e => char.IsDigit(Path.GetFileNameWithoutExtension(e.Name)[^1])).ToList();
        return numbered.Count > 0 ? numbered : files;
    }

    private static List<ExportRecord> ReadRecords(IEnumerable<ZipArchiveEntry> entries)
    {
        var records = new List<ExportRecord>();
        foreach (var entry in entries)
        {
            using var reader = new StreamReader(entry.Open());
            records.AddRange(ExportPageParser.Parse(reader.ReadToEnd()));
        }

        return [.. records.OrderByDescending(r => r.Date ?? DateTime.MinValue)];
    }

    private void ExtractMedia(List<ZipArchiveEntry> entries, List<string> warnings, CancellationToken cancellationToken)
    {
        var missing = new List<(ZipArchiveEntry Entry, string Target)>();
        foreach (var entry in entries)
        {
            if (ExportCatalog.GetMediaPath(entry.FullName) is { } path && GetMediaTarget(path) is { } target &&
                !(File.Exists(target) && new FileInfo(target).Length == entry.Length))
                missing.Add((entry, target));
        }

        if (missing.Count == 0)
            return;

        var needed = missing.Sum(m => m.Entry.Length);
        var free = new DriveInfo(Path.GetPathRoot(_root)!).AvailableFreeSpace;
        if (needed + SpareDiskBytes > free)
        {
            warnings.Add($"Photos and videos were not copied. They need {needed / 1024 / 1024:N0} MB, and the disk has only {free / 1024 / 1024:N0} MB free.");
            return;
        }

        foreach (var (entry, target) in missing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    // Entry names come from a file, so a path that leaves the media folder is refused.
    private string? GetMediaTarget(string relativePath)
    {
        if (ExportCatalog.GetMediaType(relativePath) is null)
            return null;

        var path = Path.GetFullPath(Path.Combine(_mediaRoot, relativePath));
        return path.StartsWith(_mediaRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private string GetSectionPath(string key) => Path.Combine(_root, "sections", key + ".json");

    private ExportLibraryIndex LoadIndex()
    {
        try
        {
            return File.Exists(IndexPath)
                ? JsonSerializer.Deserialize<ExportLibraryIndex>(File.ReadAllText(IndexPath), Json) ?? new()
                : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "The export library could not be opened. Add the export file again to rebuild it");
            return new();
        }
    }

    private void SaveIndex(ExportLibraryIndex index)
    {
        Directory.CreateDirectory(_root);
        WriteJson(IndexPath, index);
        _index = index;
    }

    // Written aside and then swapped, so closing the app halfway never leaves a broken file.
    private static void WriteJson<T>(string path, T value)
    {
        var temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
            JsonSerializer.Serialize(stream, value, Json);

        File.Move(temporary, path, overwrite: true);
    }
}
