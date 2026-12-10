using System.Text.RegularExpressions;
using Insgram_Manager.Interfaces;

namespace Insgram_Manager.Import.Parsers;

/// <summary>
/// Maps the folders of an Instagram export to the groups shown in the app. Folder and file names are
/// English in every export language, so they also give each page its name.
/// </summary>
public static partial class ExportCatalog
{
    public const string PeopleGroup = "people";
    public const string MediaGroup = "media";
    public const string LoggedGroup = "logged";
    public const string SecurityGroup = "security";

    public sealed record Group(string Key, string Label, string Icon, string Folder);

    public static readonly IReadOnlyList<Group> Groups =
    [
        new(PeopleGroup, "Followers and following", "team", "connections"),
        new(MediaGroup, "My media", "picture", "your_instagram_activity/media"),
        new(LoggedGroup, "Logged information", "history", "logged_information"),
        new(SecurityGroup, "Login and security", "safety", "security_and_login_information"),
        new("activity", "My activity", "heart", "your_instagram_activity"),
        new("personal", "Personal information", "idcard", "personal_information"),
        new("ads", "Ads and topics", "notification", "ads_information"),
        new("preferences", "Preferences", "setting", "preferences"),
        new("apps", "Apps and websites", "appstore", "apps_and_websites_off_of_instagram")
    ];

    // Other people's messages and numbers, and payment details, stay in the ZIP file.
    private static readonly string[] PrivatePages =
    [
        "your_instagram_activity/messages/", "connections/contacts/", "your_instagram_activity/shopping/",
        "personal_information/autofill_information/"
    ];

    // Page names that repeat in several folders need their folder to make sense.
    private static readonly Dictionary<string, string> FolderPrefixes = new()
    {
        ["past_instagram_insights"] = "Insights",
        ["threads"] = "Threads",
        ["subscriptions"] = "Subscriptions"
    };

    private static readonly string[] FirstPages =
        ["posts", "reels", "stories", "profile_photos", "reposts", "link_history", "profile_searches", "login_activity", "logout_activity"];

    private static readonly Dictionary<string, string> MediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
        [".heic"] = "image/heic",
        [".mp4"] = "video/mp4",
        [".mov"] = "video/quicktime"
    };

    public static string? GetMediaType(string path) => MediaTypes.GetValueOrDefault(Path.GetExtension(path));

    /// <summary>Path of a photo or video below the export's media folder, or null for anything else.</summary>
    public static string? GetMediaPath(string entryPath) =>
        GetExportPath(entryPath) is { } path && path.StartsWith("media/", StringComparison.Ordinal) && GetMediaType(path) is not null
            ? path["media/".Length..]
            : null;

    /// <summary>Describes the page stored in a ZIP entry, or returns null when the app does not show it.</summary>
    public static ExportSection? Describe(string entryPath)
    {
        if (GetExportPath(entryPath) is not { } path ||
            !path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
            PrivatePages.Any(p => path.StartsWith(p, StringComparison.Ordinal)))
            return null;

        // The lists of people live in the database, where they can be compared and acted on.
        if (HtmlImportParser.IsRelationshipFile(path))
            return null;

        if (Groups.FirstOrDefault(g => path.StartsWith(g.Folder + "/", StringComparison.Ordinal)) is not { } group)
            return null;

        var name = PartNumberRegex().Replace(Path.GetFileNameWithoutExtension(path), string.Empty);
        var folder = path[..path.LastIndexOf('/')];
        var label = Humanize(name);
        if (FolderPrefixes.TryGetValue(folder[(folder.LastIndexOf('/') + 1)..], out var prefix))
            label = $"{prefix}: {char.ToLowerInvariant(label[0])}{label[1..]}";

        return new ExportSection
        {
            Key = KeyRegex().Replace($"{folder}.{name}".ToLowerInvariant().Replace('/', '.'), string.Empty),
            Group = group.Key,
            Label = label
        };
    }

    /// <summary>Order of a page inside its group: the well-known ones first, then by name.</summary>
    public static int GetRank(ExportSection section)
    {
        if (section.Label.Contains(':'))
            return FirstPages.Length + 1;

        var index = Array.IndexOf(FirstPages, section.Key[(section.Key.LastIndexOf('.') + 1)..]);
        return index < 0 ? FirstPages.Length : index;
    }

    // Drops anything before the export's own folders, such as a wrapping folder added by another program.
    private static string? GetExportPath(string entryPath)
    {
        var segments = entryPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var start = Array.FindIndex(segments, s => s == "media" || Groups.Any(g => g.Folder.Split('/')[0] == s));
        return start < 0 ? null : string.Join('/', segments[start..]);
    }

    private static string Humanize(string name)
    {
        var text = name.Replace('_', ' ').Trim();
        return text.Length == 0 ? "Other" : char.ToUpperInvariant(text[0]) + text[1..];
    }

    [GeneratedRegex(@"_\d+$")]
    private static partial Regex PartNumberRegex();

    [GeneratedRegex(@"[^a-z0-9._-]")]
    private static partial Regex KeyRegex();
}
