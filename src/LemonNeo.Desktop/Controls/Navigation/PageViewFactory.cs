using Avalonia.Controls;
using LemonNeo.Desktop.Controls.Shared;
using LemonNeo.Desktop.ViewModels.Accounts;
using LemonNeo.Desktop.ViewModels.Catalog;
using LemonNeo.Desktop.ViewModels.Discovery;
using LemonNeo.Desktop.ViewModels.Library;
using LemonNeo.Desktop.ViewModels.Lyrics;
using LemonNeo.Desktop.ViewModels.Metadata;
using LemonNeo.Desktop.ViewModels.Online;
using LemonNeo.Desktop.ViewModels.Search;
using LemonNeo.Desktop.ViewModels.Settings;
using LemonNeo.Desktop.ViewModels.Shared;
using LemonNeo.Desktop.ViewModels.Tools;
using LemonNeo.Desktop.Views.Accounts;
using LemonNeo.Desktop.Views.Catalog;
using LemonNeo.Desktop.Views.Discovery;
using LemonNeo.Desktop.Views.Library;
using LemonNeo.Desktop.Views.Lyrics;
using LemonNeo.Desktop.Views.Metadata;
using LemonNeo.Desktop.Views.Online;
using LemonNeo.Desktop.Views.Search;
using LemonNeo.Desktop.Views.Settings;
using LemonNeo.Desktop.Views.Tools;

namespace LemonNeo.Desktop.Controls.Navigation;

internal static class PageViewFactory
{
    public static Control Create(PageViewModel model)
    {
        Control view = model switch
        {
            DiscoveryViewModel => new DiscoveryView(),
            DiscoveryDetailViewModel => new DiscoveryDetailView(),
            LibraryHomeViewModel => new LibraryHomeView(),
            LibraryViewModel => new LibraryView(),
            SearchViewModel => new SearchView(),
            OnlineViewModel => new OnlineView(),
            AccountsViewModel => new AccountsView(),
            CatalogDetailViewModel => new CatalogDetailView(),
            LyricsViewModel => new LyricsView(),
            TrackEditorPageViewModel => new TrackEditorView(),
            ToolsViewModel => new ToolsView(),
            SettingsViewModel => new SettingsView(),
            _ => throw new ArgumentException($"No view registered for {model.GetType().Name}.")
        };
        view.DataContext = model;
        if (view is not LibraryView) PageBottomFade.Attach(view);
        return view;
    }
}
