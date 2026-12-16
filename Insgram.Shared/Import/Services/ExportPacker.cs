using System.IO.Compression;
using Insgram_Manager.Import.Parsers;

namespace Insgram_Manager.Import.Services;

/// <summary>
/// Turns what the user has into one ZIP the import reads: an export someone already opened (a folder),
/// or single files picked from it. Some phones cannot pick the ZIP itself, only the files inside.
/// </summary>
public static class ExportPacker
{
    private const string ListsFolder = "connections/followers_and_following/";

    /// <summary>A ZIP that holds the follower and following lists, not only media.</summary>
    public static bool HasLists(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            return zip.Entries.Any(e => HtmlImportParser.IsRelationshipFile(e.FullName));
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>A folder holds an opened export when the lists are somewhere inside it.</summary>
    public static bool HasLists(DirectoryInfo folder) =>
        folder.EnumerateFiles("*.htm*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 })
            .Any(f => HtmlImportParser.IsRelationshipFile(Path.GetRelativePath(folder.FullName, f.FullName)));

    /// <summary>Packs an opened export folder with its own paths, so media and history are read too.</summary>
    public static string PackFolder(DirectoryInfo folder)
    {
        var target = NewTempZip();
        ZipFile.CreateFromDirectory(folder.FullName, target, CompressionLevel.NoCompression, includeBaseDirectory: false);
        return target;
    }

    /// <summary>
    /// Packs single files. Their folders are lost when they are picked, so the lists go where Instagram keeps them.
    /// Returns null when none of the files is a list.
    /// </summary>
    public static async Task<string?> PackFilesAsync(IEnumerable<(string Name, Stream Content)> files, CancellationToken cancellationToken = default)
    {
        var target = NewTempZip();
        var hasLists = false;
        await using (var output = File.Create(target))
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, source) in files)
            {
                await using var content = source;
                var isList = HtmlImportParser.IsRelationshipFile(name);
                var path = (isList ? ListsFolder : string.Empty) + Path.GetFileName(name);
                if (!used.Add(path))
                    continue;

                hasLists |= isList;
                await using var entry = zip.CreateEntry(path, CompressionLevel.NoCompression).Open();
                await content.CopyToAsync(entry, cancellationToken);
            }
        }

        if (hasLists)
            return target;

        File.Delete(target);
        return null;
    }

    private static string NewTempZip() =>
        Path.Combine(Path.GetTempPath(), $"InsgramManager_Pack_{Guid.NewGuid():N}.zip");
}
