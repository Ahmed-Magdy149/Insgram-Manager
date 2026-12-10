using Insgram_Manager.Components.Shared;
using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.Components;

namespace Insgram_Manager.Components.Layout;

/// <summary>
/// Code-behind for the menu. The data groups mirror the folders of the imported export, with live counts.
/// </summary>
public class NavMenuBase : DataOverviewComponentBase
{
    // The other folders are long and rarely opened, so they stay behind "Everything in my file".
    private static readonly string[] MenuGroups =
        [ExportCatalog.PeopleGroup, ExportCatalog.MediaGroup, ExportCatalog.LoggedGroup, ExportCatalog.SecurityGroup];

    [Parameter]
    public EventCallback OnNavigate { get; set; }

    protected IReadOnlyList<DataGroup> Groups { get; private set; } = [];

    protected override Task OnOverviewLoadedAsync()
    {
        // A group that is not in the file still shows, so the user can see what is missing.
        Groups = ExportCatalog.Groups
            .Where(g => MenuGroups.Contains(g.Key))
            .Select(g => Overview!.Groups.FirstOrDefault(o => o.Key == g.Key) ?? new DataGroup(g.Key, g.Label, g.Icon, []))
            .ToList();
        return Task.CompletedTask;
    }

    protected static bool IsOpenAtStart(DataGroup group) => group.Key is ExportCatalog.PeopleGroup or ExportCatalog.MediaGroup;

    protected Task HandleNavigate() => OnNavigate.InvokeAsync();
}
