using Microsoft.Data.Sqlite;

namespace Insgram_Manager.Infrastructure;

/// <summary>
/// One folder for the database and the Instagram login, so the website and the desktop app show the same data.
/// A different path in the settings is respected.
/// </summary>
public static class AppDataFolder
{
    private const string OldDatabase = "insgram.db";

    public static string Root { get; private set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InsgramManager");

    public static void Use(ConfigurationManager configuration, string contentRoot)
    {
        if (configuration["DataFolder"] is { Length: > 0 } folder)
            Root = Path.GetFullPath(folder);

        if (configuration.GetConnectionString("DefaultConnection") != $"Data Source={OldDatabase}")
            return;

        Directory.CreateDirectory(Root);
        var database = Path.Combine(Root, OldDatabase);
        var profiles = Path.Combine(Root, "browserprofiles");

        // Older versions kept the data inside the project. It is copied once, and the old files stay where they are.
        if (!File.Exists(database) && FindOldFolder(contentRoot) is { } old)
        {
            if (FindOldProfiles(old) is { } oldProfiles)
                CopyFolder(oldProfiles, profiles);

            CopyDatabase(Path.Combine(old, OldDatabase), database);
        }

        configuration["ConnectionStrings:DefaultConnection"] = $"Data Source={database}";
        configuration["BrowserAuth:ProfilesDirectory"] = profiles;
    }

    /// <summary>The desktop app runs from "dist" inside the project, so the folders above are checked too.</summary>
    private static string? FindOldFolder(string contentRoot)
    {
        for (var folder = new DirectoryInfo(contentRoot); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, OldDatabase)))
                return folder.FullName;
        }

        return null;
    }

    private static string? FindOldProfiles(string oldFolder)
    {
        var bin = new DirectoryInfo(Path.Combine(oldFolder, "bin"));
        var candidates = new List<DirectoryInfo> { new(Path.Combine(AppContext.BaseDirectory, "browserprofiles")) };

        if (bin.Exists)
            candidates.AddRange(bin.EnumerateDirectories("browserprofiles", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3 }));

        return candidates.Where(folder => folder.Exists).MaxBy(folder => folder.LastWriteTimeUtc)?.FullName;
    }

    private static void CopyDatabase(string from, string to)
    {
        // Copied aside and then renamed, so closing the app halfway never leaves half a database.
        var temporary = to + ".tmp";
        File.Delete(temporary);

        using (var source = new SqliteConnection($"Data Source={from};Mode=ReadOnly;Pooling=False"))
        using (var target = new SqliteConnection($"Data Source={temporary};Pooling=False"))
        {
            source.Open();
            target.Open();
            source.BackupDatabase(target);
        }

        File.Move(temporary, to);
    }

    private static void CopyFolder(string from, string to)
    {
        if (!Directory.Exists(from))
            return;

        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
