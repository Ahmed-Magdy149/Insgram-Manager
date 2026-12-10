using Insgram_Manager.Components.Shared;
using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Services.People;
using Microsoft.AspNetCore.Components;

namespace Insgram_Manager.Components.Pages;

/// <summary>
/// Code-behind for "Everything in my file" and for each page in it: media as a gallery, the rest as a list.
/// </summary>
public class MyDataPageBase : DataOverviewComponentBase
{
    [Inject]
    private IExportLibrary Library { get; set; } = default!;

    [Parameter]
    public string? Key { get; set; }

    private IReadOnlyList<ExportRecord> _records = [];
    private string? _loadedKey;

    protected ExportSection? Section { get; private set; }
    protected DataGroup? Group { get; private set; }
    protected IReadOnlyList<ExportRecord> Matching { get; private set; } = [];
    protected bool IsGallery { get; private set; }
    protected string? Search { get; set; }
    protected int PageNumber { get; private set; } = 1;

    protected int PageSize => IsGallery ? 24 : 50;
    protected int PageCount => Math.Max(1, (int)Math.Ceiling(Matching.Count / (double)PageSize));
    protected IEnumerable<ExportRecord> Visible => Matching.Skip((PageNumber - 1) * PageSize).Take(PageSize);

    protected override async Task OnParametersSetAsync()
    {
        if (Key != _loadedKey)
            await LoadSectionAsync();
    }

    protected override Task OnOverviewLoadedAsync() => LoadSectionAsync();

    private async Task LoadSectionAsync()
    {
        var isOtherPage = Key != _loadedKey;
        _loadedKey = Key;
        Section = Library.Index.Sections.FirstOrDefault(s => s.Key == Key);
        Group = Overview?.Groups.FirstOrDefault(g => g.Key == Section?.Group);

        try
        {
            _records = Section is null ? [] : await Library.GetRecordsAsync(Section.Key);
        }
        catch (Exception ex)
        {
            _records = [];
            await HandleErrorAsync("This page could not be opened. Add your file again to rebuild it.", ex);
        }

        IsGallery = Section?.Group == ExportCatalog.MediaGroup && _records.Any(r => r.Media.Count > 0);
        if (isOtherPage)
            Search = null;

        ApplySearch();
    }

    protected void ApplySearch()
    {
        var terms = PeopleText.SplitTerms(Search);
        Matching = terms.Count == 0 ? _records : _records.Where(r => terms.Any(GetSearchText(r).Contains)).ToList();
        PageNumber = 1;
    }

    protected void GoToPage(int page) => PageNumber = Math.Clamp(page, 1, PageCount);

    protected string? GetMediaUrl(string path) =>
        Library.FindMedia(path) is null ? null : $"export-media/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}";

    protected static bool IsVideo(string path) => ExportCatalog.GetMediaType(path)?.StartsWith("video/") == true;

    // Browsers other than Safari cannot show Apple's HEIC photos.
    protected static bool IsImage(string path) => ExportCatalog.GetMediaType(path) is { } type && type.StartsWith("image/") && type != "image/heic";

    private static string GetSearchText(ExportRecord record) =>
        PeopleText.Normalize($"{record.Title}\n{record.Url}\n{string.Join('\n', record.Fields.Select(f => f.Value))}");
}
