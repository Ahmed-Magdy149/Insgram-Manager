namespace Insgram_Manager.Interfaces;

public sealed record DataItem(string Label, string Href, int Count);

public sealed record DataGroup(string Key, string Label, string Icon, IReadOnlyList<DataItem> Items);

public sealed record DataOverview
{
    public IReadOnlyDictionary<PeopleSegment, int> People { get; init; } = new Dictionary<PeopleSegment, int>();
    public IReadOnlyList<DataGroup> Groups { get; init; } = [];
    public ImportSummary? LastImport { get; init; }

    public bool HasData => Groups.Any(g => g.Items.Any(i => i.Count > 0));
}

/// <summary>
/// The single source of every number in the menu, the dashboard and the import page, so they always agree.
/// </summary>
public interface IDataOverviewService
{
    /// <summary>Raised after an import or a job changed the data. Handlers run on a background thread.</summary>
    event Action? Changed;

    Task<DataOverview> GetAsync();

    /// <summary>Call after changing data. The next read counts everything again.</summary>
    void Invalidate();
}
