using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Library;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Metadata;

namespace LemonNeo.Desktop.Views.Metadata;

public partial class MatchTracksDialog : Window
{
    private readonly DesktopContext _context = null!;
    private readonly Guid _playlistId;
    private readonly MatchTrackDraft[] _rows = [];
    private readonly List<CheckBox> _sources = [];
    private CancellationTokenSource? _search;
    private bool _saving;
    private bool _updating;

    public MatchTracksDialog() => InitializeComponent();

    internal MatchTracksDialog(DesktopContext context, Playlist playlist, IReadOnlyList<PlaylistItem> items) : this()
    {
        _context = context;
        _playlistId = playlist.Id;
        var loader = context.Host.Get<ArtworkService>();
        var providers = context.Host.Get<IProviderRegistry>();
        string SourceName(string id) => SourceNameResolver.Resolve(id, providers);
        _rows = items.Select(item =>
            new MatchTrackDraft(item.Id, item.Track, context.Text, loader, Refresh, SourceName)).ToArray();
        Tracks.ItemsSource = _rows;
        Tracks.SelectedIndex = 0;
        PlaylistLabel.Text = playlist.Name;
        Summary.Text = context.Text.Format("SelectedTrackCount", _rows.Length);

        foreach (var source in context.Host.Get<MetadataService>().GetSources(
                     context.Host.Get<IPlaybackSourceProviderRegistry>()))
        {
            var missing = _rows.Count(row => !MetadataService.HasPlatformId(row.Original, source.Namespace));
            var check = new CheckBox
            {
                Content = SourceName(source.Namespace),
                Tag = source.Namespace, IsChecked = missing > 0 && source.Selected,
                IsEnabled = missing > 0, HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var count = new TextBlock
            {
                Text = missing == 0 ? context.Text["MatchHasId"] : context.Text.Format("MatchMissing", missing),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right,
                IsHitTestVisible = false, Classes = { "caption" }
            };
            check.Click += (_, _) => Refresh();
            _sources.Add(check);
            Sources.Children.Add(new Grid { Children = { check, count } });
        }
        if (_sources.Count == 0) Hint.Text = context.Text["NoMetadataSources"];
        Closing += (_, e) => e.Cancel = _saving;
        Closed += (_, _) => _search?.Cancel();
        Refresh();
    }

    private void Refresh()
    {
        if (_updating) return;
        if (!Review.IsVisible)
        {
            SearchButton.IsEnabled = _sources.Any(c => c.IsChecked == true);
            return;
        }
        var changed = _rows.Count(r => r.HasChanges);
        var count = _rows.Count(r => r.Included);
        SelectChanges.IsChecked = count == 0 ? false : count == changed ? true : null;
        SelectChanges.IsEnabled = changed > 0;
        SaveButton.IsEnabled = count > 0;
        SaveLabel.Text = _context.Text.Format("MatchSave", count);
        Summary.Text = _context.Text.Format("MatchChangedCount", changed);
    }

    private void OnSelectChanges(object? sender, RoutedEventArgs args)
    {
        _updating = true;
        foreach (var row in _rows.Where(r => r.HasChanges)) row.Included = SelectChanges.IsChecked == true;
        _updating = false;
        Refresh();
    }

    private void OnSelectTrack(object? sender, SelectionChangedEventArgs args)
    {
        if (args.Source != Tracks || !Review.IsVisible) return;
        Details.Content = Tracks.SelectedItem;
        Review.ScrollToHome();
    }

    private void OnCancel(object? sender, RoutedEventArgs args) => Close(false);

    private async void OnSearch(object? sender, RoutedEventArgs args)
    {
        var targets = _sources.Where(c => c.IsChecked == true).Select(c => (string)c.Tag!).ToArray();
        if (targets.Length == 0 || _search is not null || Review.IsVisible) return;
        using var search = new CancellationTokenSource();
        _search = search;
        Setup.IsVisible = SearchButton.IsVisible = false;
        Searching.IsVisible = true;
        ProgressBar.Maximum = _rows.Length;
        ProgressBar.Value = 0;
        ProgressLabel.Text = _context.Text.Format("MatchProgress", 0, _rows.Length);
        try
        {
            var service = _context.Host.Get<MetadataService>();
            var results = new MetadataLookupResult[_rows.Length];
            var options = new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = search.Token };
            await Parallel.ForEachAsync(Enumerable.Range(0, _rows.Length), options, async (i, token) =>
            {
                results[i] = await service.LookupMissingAsync(_rows[i].Original, targets, token);
                Dispatcher.UIThread.Post(() =>
                {
                    if (_search != search || search.IsCancellationRequested) return;
                    ProgressBar.Value++;
                    ProgressLabel.Text = _context.Text.Format("MatchProgress", ProgressBar.Value, _rows.Length);
                });
            });
            search.Token.ThrowIfCancellationRequested();
            // Keep candidates local until every lookup is complete, including searches with no reliable hit.
            for (var i = 0; i < _rows.Length; i++) _rows[i].SetResults(targets, results[i]);
            Searching.IsVisible = false;
            Review.IsVisible = SelectChanges.IsVisible = SaveButton.IsVisible = true;
            Details.Content = Tracks.SelectedItem;
            Refresh();
        }
        catch (OperationCanceledException) when (search.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Summary.Text = ex.Message;
            Searching.IsVisible = false;
            Setup.IsVisible = SearchButton.IsVisible = true;
        }
        finally { _search = null; }
    }

    private async void OnSave(object? sender, RoutedEventArgs args)
    {
        if (_saving) return;
        try
        {
            var changes = new List<(Guid, Track, Track)>();
            foreach (var row in _rows.Where(r => r.Included))
            {
                try { changes.Add((row.ItemId, row.Original, row.Build())); }
                catch (ArgumentException)
                {
                    Tracks.SelectedItem = row;
                    Tracks.ScrollIntoView(row);
                    throw;
                }
            }
            if (changes.Count == 0) return;
            _saving = true;
            Workspace.IsEnabled = CancelButton.IsEnabled = SaveButton.IsEnabled = false;
            var saved = await _context.Host.Get<PlaylistService>().SaveMetadataChangesAsync(_playlistId, changes);
            _saving = false;
            if (saved) Close(true);
            else Summary.Text = _context.Text["MatchStale"];
        }
        catch (Exception ex) { Summary.Text = ex.Message; }
        finally
        {
            _saving = false;
            Workspace.IsEnabled = CancelButton.IsEnabled = SaveButton.IsEnabled = true;
        }
    }
}
