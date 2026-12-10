using Insgram_Manager.Components.Shared;
using Insgram_Manager.Import.Parsers;
using Insgram_Manager.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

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

    // Groups stay open once opened, so the menu never closes under the user's hand.
    private readonly HashSet<string> _opened = [ExportCatalog.PeopleGroup];

    protected override Task OnInitializedAsync()
    {
        NavigationManager.LocationChanged += OnLocationChanged;
        return base.OnInitializedAsync();
    }

    /// <summary>The people lists are open from the start, and so is the group of the page on screen.</summary>
    protected bool IsOpen(DataGroup group)
    {
        var page = Uri.UnescapeDataString(NavigationManager.ToBaseRelativePath(NavigationManager.Uri)).Split('?', '#')[0];
        if (group.Items.Any(i => i.Href.Equals(page, StringComparison.OrdinalIgnoreCase)))
            _opened.Add(group.Key);

        return _opened.Contains(group.Key);
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e) => InvokeAsync(StateHasChanged);

    protected override void Dispose(bool disposing)
    {
        NavigationManager.LocationChanged -= OnLocationChanged;
        base.Dispose(disposing);
    }

    protected Task HandleNavigate() => OnNavigate.InvokeAsync();
}
