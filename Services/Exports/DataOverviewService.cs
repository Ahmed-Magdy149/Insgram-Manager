using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Interfaces;
using Insgram_Manager.Services.People;

namespace Insgram_Manager.Services.Exports;

/// <inheritdoc cref="IDataOverviewService"/>
public sealed class DataOverviewService(IPeopleService peopleService, IExportLibrary library) : IDataOverviewService
{
    private readonly object _gate = new();
    private Task<DataOverview>? _current;

    public event Action? Changed;

    public Task<DataOverview> GetAsync()
    {
        lock (_gate)
        {
            if (_current is null || _current.IsFaulted || _current.IsCanceled)
                _current = LoadAsync();

            return _current;
        }
    }

    public void Invalidate()
    {
        lock (_gate)
            _current = null;

        Changed?.Invoke();
    }

    private async Task<DataOverview> LoadAsync()
    {
        var people = await peopleService.GetPeopleAsync();
        var counts = PeopleLists.All.ToDictionary(
            l => l.Segment,
            l => peopleService.Filter(people, new PeopleFilter { Segment = l.Segment }).Count);
        var index = library.Index;

        return new DataOverview
        {
            People = counts,
            LastImport = index.LastImport,
            Groups = ExportCatalog.Groups
                .Select(g => new DataGroup(g.Key, g.Label, g.Icon, BuildItems(g.Key, index, counts)))
                .Where(g => g.Items.Count > 0)
                .ToList()
        };
    }

    private static List<DataItem> BuildItems(string group, ExportLibraryIndex index, Dictionary<PeopleSegment, int> counts)
    {
        var pages = index.Sections
            .Where(s => s.Group == group)
            .OrderBy(ExportCatalog.GetRank)
            .ThenBy(s => s.Label, StringComparer.OrdinalIgnoreCase)
            .Select(s => new DataItem(s.Label, $"data/{s.Key}", s.Count))
            .ToList();

        if (group != ExportCatalog.PeopleGroup)
            return pages;

        // Instagram lists hashtags right after the people being followed.
        var items = PeopleLists.Exported.Select(l => new DataItem(l.Label, l.Href, counts[l.Segment])).ToList();
        items.InsertRange(items.FindIndex(i => i.Href == PeopleLists.Get(PeopleSegment.Following).Href) + 1, pages);
        return items;
    }
}
