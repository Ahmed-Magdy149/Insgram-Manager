using Insgram_Manager.Domain.Enums;

namespace Insgram_Manager.Interfaces;

/// <summary>One entry of an export page: a post, a login, a search, a visited link and so on.</summary>
public sealed record ExportRecord
{
    public string? Title { get; init; }
    public DateTime? Date { get; init; }
    public string? Url { get; init; }

    /// <summary>Photos and videos of this entry, relative to the library's media folder.</summary>
    public IReadOnlyList<string> Media { get; init; } = [];

    public IReadOnlyList<ExportField> Fields { get; init; } = [];
}

public sealed record ExportField(string Label, string Value);

/// <summary>One page of the export that the app can open, such as Stories or Login activity.</summary>
public sealed record ExportSection
{
    public required string Key { get; init; }
    public required string Group { get; init; }
    public required string Label { get; init; }
    public int Count { get; init; }
}

/// <summary>What one import did to one list of people.</summary>
public sealed record ListChange(RelationshipType Type, int InFile, int Added, int Removed);

/// <summary>What the newest file brought into the app.</summary>
public sealed record ImportSummary
{
    public required string FileName { get; init; }
    public DateTime ImportedAt { get; init; }
    public IReadOnlyList<ListChange> Lists { get; init; } = [];

    /// <summary>Groups that had at least one page in the file.</summary>
    public IReadOnlyList<string> Groups { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record ExportLibraryIndex
{
    public IReadOnlyList<ExportSection> Sections { get; init; } = [];
    public ImportSummary? LastImport { get; init; }
}

public sealed record LibraryUpdate(IReadOnlyList<string> Groups, IReadOnlyList<string> Warnings);

/// <summary>
/// Keeps the parts of the export that are not lists of people (media, history, activity) in a private local folder.
/// Chats, synced contacts and payment information are never read.
/// </summary>
public interface IExportLibrary
{
    ExportLibraryIndex Index { get; }

    /// <summary>
    /// Reads the pages and media of an export, which may be split into several ZIP files.
    /// A page replaces its older copy; a page missing from the export keeps it.
    /// </summary>
    Task<LibraryUpdate> UpdateAsync(IReadOnlyList<string> archivePaths, bool isPartial, CancellationToken cancellationToken = default);

    Task SaveSummaryAsync(ImportSummary summary, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ExportRecord>> GetRecordsAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Where the data of earlier logins is kept.</summary>
    string ArchiveRoot { get; }

    /// <summary>Moves everything in the library to another folder and leaves the library empty.</summary>
    Task MoveToAsync(string folder, CancellationToken cancellationToken = default);

    /// <summary>Full path of a media file, or null when it is not in the library.</summary>
    string? FindMedia(string relativePath);
}
