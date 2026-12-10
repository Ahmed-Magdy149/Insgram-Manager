using System.Globalization;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using Insgram_Manager.Interfaces;

namespace Insgram_Manager.Import.Parsers;

/// <summary>
/// Reads any page of an Instagram export. Every page is a list of blocks holding an optional heading,
/// label and value rows, media, links and a date footer, whatever the account's language is.
/// </summary>
public static partial class ExportPageParser
{
    private const int MaxFields = 1000;
    private const int MaxValueLength = 2000;

    // Exports print times in UTC-8 all year, without saying so.
    private static readonly TimeSpan PrintedOffset = TimeSpan.FromHours(-8);

    public static IEnumerable<ExportRecord> Parse(string html)
    {
        foreach (var block in SplitBlocks(html))
        {
            if (ParseBlock(block) is { } record)
                yield return record;
        }
    }

    // Some pages hold thousands of blocks. Loading them one by one keeps memory low.
    private static IEnumerable<string> SplitBlocks(string html)
    {
        var main = html.IndexOf("<main", StringComparison.Ordinal);
        if (main < 0)
            yield break;

        var depth = 0;
        var start = 0;
        for (var match = BlockEdgeRegex().Match(html, main); match.Success; match = match.NextMatch())
        {
            if (match.Value == "</main>")
                yield break;

            if (match.Value[1] != '/')
            {
                if (depth++ == 0)
                    start = match.Index;
            }
            else if (--depth == 0)
            {
                yield return html[start..(match.Index + match.Length)];
            }
        }
    }

    private static ExportRecord? ParseBlock(string html)
    {
        var document = new HtmlDocument();
        document.LoadHtml(html);
        if (document.DocumentNode.FirstChild is not { } root)
            return null;

        var content = new BlockContent();
        DateTime? date = null;
        string? title = null;

        foreach (var child in root.ChildNodes)
        {
            if (child.Name == "h2" && title is null)
            {
                title = Clean(child.InnerText);
                if (child.SelectSingleNode(".//a") is { } link)
                    content.AddLink(link);
            }
            else if (HasClass(child, "_a6-o"))
            {
                date = ParseDate(child.InnerText);
            }
            else
            {
                content.Visit(child, string.Empty);
            }
        }

        // Login pages use the time as the heading.
        if (title is not null && ParseDate(title) is { } headingDate)
        {
            date ??= headingDate;
            title = null;
        }

        var fields = content.Fields
            .Where(f => f.Value != title && f.Value != content.Url)
            .Distinct()
            .Take(MaxFields)
            .ToList();

        if (string.IsNullOrEmpty(title) && content.Media.Count == 0 && content.Url is null && fields.Count == 0)
            return null;

        return new ExportRecord
        {
            Title = string.IsNullOrEmpty(title) ? null : title,
            Date = date ?? content.FirstDate,
            Url = content.Url,
            Media = [.. content.Media.Distinct()],
            Fields = fields
        };
    }

    private sealed class BlockContent
    {
        public List<ExportField> Fields { get; } = [];
        public List<string> Media { get; } = [];
        public string? Url { get; private set; }
        public DateTime? FirstDate { get; private set; }

        public void Visit(HtmlNode node, string label)
        {
            switch (node.Name)
            {
                case "#text":
                    AddField(label, node.InnerText);
                    break;

                case "img":
                    AddMedia(node.GetAttributeValue("src", string.Empty));
                    break;

                // Its children only repeat the link for browsers without video.
                case "video":
                    AddMedia(node.GetAttributeValue("src", string.Empty));
                    break;

                case "a":
                    AddLink(node);
                    VisitChildren(node, label);
                    break;

                case "tr" when node.ChildNodes.Where(c => c.Name == "td").ToList() is [var name, var value]:
                    VisitChildren(value, Clean(name.InnerText));
                    break;

                default:
                    VisitChildren(node, label);
                    break;
            }
        }

        private void VisitChildren(HtmlNode node, string label)
        {
            var children = node.ChildNodes.Where(c => c.Name != "#text" || !string.IsNullOrWhiteSpace(c.InnerText)).ToList();
            for (var i = 0; i < children.Count; i++)
            {
                var child = children[i];
                var isLast = i == children.Count - 1;

                // These come right before the value they describe.
                var isLabel = child.Name == "h2" ||
                              (!isLast && ((node.Name == "td" && child.Name == "#text") || HasClass(child, "_a6_q") || HasClass(child, "_a6-q")));
                if (isLabel)
                    label = Clean(child.InnerText);
                else
                    Visit(child, label);
            }
        }

        public void AddLink(HtmlNode node)
        {
            var href = HtmlEntity.DeEntitize(node.GetAttributeValue("href", string.Empty)).Trim();
            if (href.StartsWith("media/", StringComparison.OrdinalIgnoreCase))
                AddMedia(href);
            else
                SetUrl(href);
        }

        private void SetUrl(string value)
        {
            if (Url is null && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !IsExpiringLink(value))
                Url = value;
        }

        // Links to Instagram's picture servers stop working within days.
        private static bool IsExpiringLink(string value) =>
            Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            (uri.Host.EndsWith("cdninstagram.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("fbcdn.net", StringComparison.OrdinalIgnoreCase));

        private void AddMedia(string path)
        {
            path = HtmlEntity.DeEntitize(path).Trim();
            if (ExportCatalog.GetMediaPath(path) is { } mediaPath)
                Media.Add(mediaPath);
        }

        private void AddField(string label, string rawValue)
        {
            var value = Clean(rawValue);
            if (value.Length == 0 || IsExpiringLink(value))
                return;

            if (ParseDate(value) is { } date)
            {
                FirstDate ??= date;

                // A date without a label is the date of the whole entry.
                if (label.Length == 0)
                    return;

                value = date.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            }
            else if (value.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                SetUrl(value);
            }

            Fields.Add(new ExportField(label, value));
        }
    }

    private static bool HasClass(HtmlNode node, string name) =>
        node.NodeType == HtmlNodeType.Element && node.GetClasses().Contains(name);

    private static string Clean(string? value)
    {
        var text = HtmlEntity.DeEntitize(value ?? string.Empty).Trim().Trim('‎', '‏').Trim();
        return text.Length <= MaxValueLength ? text : text[..MaxValueLength] + "…";
    }

    private static DateTime? ParseDate(string value)
    {
        if (value.Length is < 10 or > 80)
            return null;

        var text = HtmlImportParser.ToEnglishDate(HtmlEntity.DeEntitize(value));
        if (IsoDateRegex().IsMatch(text))
        {
            return DateTime.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var iso) ? iso : null;
        }

        // Some pages print "1:05:03ص" without a space.
        text = ArabicDayPartRegex().Replace(text, m => m.Groups[1].Value + (m.Groups[2].Value == "ص" ? " AM" : " PM"));
        if (!PrintedDateRegex().IsMatch(text) || !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var printed))
            return null;

        return new DateTimeOffset(printed, PrintedOffset).UtcDateTime;
    }

    [GeneratedRegex(@"</?div\b[^>]*>|</main>")]
    private static partial Regex BlockEdgeRegex();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}")]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"^\p{L}{3,9} \d{1,2}, \d{4} \d{1,2}:\d{2}(:\d{2})? ?[AaPp][Mm]$")]
    private static partial Regex PrintedDateRegex();

    [GeneratedRegex(@"(\d)\s*([صم])$")]
    private static partial Regex ArabicDayPartRegex();
}
