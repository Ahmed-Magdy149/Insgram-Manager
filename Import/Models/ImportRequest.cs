namespace Insgram_Manager.Import.Models;

/// <summary>
/// Represents an import request with source file and format metadata.
/// Prepared for Phase 2 — no implementation yet.
/// </summary>
public sealed class ImportRequest
{
    public string FileName { get; set; } = string.Empty;

    public Stream? FileStream { get; set; }

    public ImportFormat Format { get; set; } = ImportFormat.Json;

    /// <summary>
    /// Accept an export whose lists are much shorter than the stored ones instead of treating it as incomplete.
    /// </summary>
    public bool AllowLargeRemovals { get; set; }

    /// <summary>
    /// The export covers only some dates, so a missing person means nothing. Only adds and updates people.
    /// </summary>
    public bool IsPartial { get; set; }

    /// <summary>
    /// Full paths of the other ZIP files when Instagram split the export. They hold media and history, not lists.
    /// </summary>
    public IReadOnlyList<string> OtherParts { get; set; } = [];
}

/// <summary>
/// Supported import formats.
/// </summary>
public enum ImportFormat
{
    Json = 0,
    Csv = 1,
    Html = 2
}
