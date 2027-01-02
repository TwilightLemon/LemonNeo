using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Lyrics;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using static LemonNeo.Desktop.Services.LanguageManager;

namespace LemonNeo.Desktop.Views.Lyrics;

internal sealed record LyricsChoice(LyricsLookupResult? Selection);

public sealed record LyricsSearchRow(LyricsMatch Match, bool IsCurrent, bool IsPreferred, bool IsSearch,
    string SourceName, ProviderIcon? Icon = null)
{
    public string Title => IsSearch ? Match.Track.Title : SourceName;
    public string Score => Match.Confidence.ToString("P0");
    public string Source => $"{(IsSearch ? SourceName : Match.Id.Kind)}  ·  #{Match.Id.Value}";
    public string Duration => FormatTime(Match.Track.Duration);
    public string Description => string.Join(" · ", new[] { Artists(Match.Track), Match.Track.Album?.Title }
        .Where(value => !string.IsNullOrWhiteSpace(value)));

    internal static string Artists(Track track) => string.Join(" / ", track.Artists.Select(a => a.Name));
    internal static string FormatTime(TimeSpan? time) => time is { } t
        ? $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 10:00}" : "";
}

public partial class LyricsSearchDialog : Window
{
    private sealed record SourceOption(string? Namespace, string Name)
    {
        public override string ToString() => Name;
    }

    private readonly LyricsService _service = null!;
    private readonly Track _track = null!;
    private readonly LyricsLookupResult? _current;
    private readonly bool _linked;
    private readonly IProviderRegistry? _providers;
    private LyricsSearchRow[] _rows = [];
    private CancellationTokenSource? _search;
    private CancellationTokenSource? _preview;
    private LyricsLookupResult? _selection;

    public LyricsSearchDialog() => InitializeComponent();

    internal LyricsSearchDialog(LyricsService service, Track track, LyricsLookupResult? current, bool linked = false,
        IProviderRegistry? providers = null) : this()
    {
        _service = service;
        _track = track;
        _current = current;
        _linked = linked;
        _providers = providers;
        TrackLabel.Text = string.Join("  ·  ", new[] { track.Title, LyricsSearchRow.Artists(track) }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        DurationLabel.Text = LyricsSearchRow.FormatTime(track.Duration);
        AutomaticButton.IsVisible = track.PreferredLyricsId is not null;
        Query.Text = MetadataService.GetTrackSearchKeyword(track);
        Opened += (_, _) => ShowMatchedSources();
        SourceTabs.SelectionChanged += async (_, e) =>
        {
            if (e.Source != SourceTabs) return;
            if (SourceTabs.SelectedIndex == 0)
            {
                ShowMatchedSources();
                return;
            }
            SearchFields.IsVisible = true;
            Query.Focus();
            Query.SelectAll();
            await SearchAsync();
        };
        Closed += (_, _) =>
        {
            _search?.Cancel();
            _preview?.Cancel();
        };
    }

    private async void OnSearch(object? sender, RoutedEventArgs e) => await SearchAsync();

    private async void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await SearchAsync();
    }

    private async void OnRestoreQuery(object? sender, RoutedEventArgs e)
    {
        Query.Text = MetadataService.GetTrackSearchKeyword(_track);
        await SearchAsync();
    }

    private void ResetRows()
    {
        _search?.Cancel();
        _rows = [];
        SourceFilter.ItemsSource = null;
        SourceFilter.IsVisible = false;
        Matches.ItemsSource = null;
        ClearPreview();
        CountLabel.Text = GetCurrentValue(Keys.MatchResults);
        PartialLabel.IsVisible = false;
    }

    private IReadOnlyList<LyricsMatch> AvailableSources() =>
        _service.GetSources(_track, _current?.ResolvedId ?? _current?.Lyrics?.SourceId);

    private void ShowMatchedSources()
    {
        ResetRows();
        SearchFields.IsVisible = false;
        ApplyButton.Content = GetCurrentValue(Keys.UseLyrics);
        SaveHint.Text = GetCurrentValue(_linked ? Keys.LyricsSaveHint : Keys.LyricsTemporaryHint);
        ShowRows(AvailableSources(), false, false);
    }

    private void ShowRows(IEnumerable<LyricsMatch> candidates, bool search, bool failed)
    {
        var currentId = _current?.ResolvedId ?? _current?.Lyrics?.SourceId;
        bool Is(ExternalMusicId? id, LyricsMatch m) => id is not null &&
            MusicCacheIdentity.Normalize(id) == MusicCacheIdentity.Normalize(m.Id);
        _rows = candidates.Select(m => new LyricsSearchRow(m, Is(currentId, m),
            Is(_track.PreferredLyricsId, m), search,
            SourceNameResolver.Resolve(m.Id.Namespace, _providers),
            SourceIconResolver.ForNamespace(m.Id.Namespace, _providers))).ToArray();
        PartialLabel.IsVisible = failed && _rows.Length > 0;
        SearchMessage.Text = _rows.Length > 0 ? "" : GetCurrentValue(!search ? Keys.LyricsNoMatched :
            failed ? Keys.LyricsSearchFailed : Keys.LyricsNoResults);
        var sources = _rows.DistinctBy(row => row.Match.Id.Namespace, StringComparer.OrdinalIgnoreCase)
            .Select(row => new SourceOption(row.Match.Id.Namespace, row.SourceName)).ToArray();
        var names = sources.CountBy(source => source.Name).ToDictionary();
        SourceFilter.IsVisible = sources.Length > 1;
        SourceFilter.ItemsSource = sources.Select(source => names[source.Name] > 1
                ? source with { Name = $"{source.Name} ({source.Namespace})" } : source)
            .Prepend(new SourceOption(null, GetCurrentValue(Keys.AllSearchSources))).ToArray();
        SourceFilter.SelectedIndex = 0;
    }

    private async Task SearchAsync()
    {
        if (SourceTabs.SelectedIndex != 1) return;
        ResetRows();
        var query = Query.Text?.Trim();
        if (string.IsNullOrEmpty(query))
        {
            SearchMessage.Text = GetCurrentValue(Keys.SearchQueryRequired);
            return;
        }

        using var search = new CancellationTokenSource();
        _search = search;
        SearchMessage.Text = GetCurrentValue(Keys.LyricsLoading);
        try
        {
            var result = await Task.Run(() => _service.SearchAsync(_track, query, search.Token), search.Token);
            if (search.IsCancellationRequested) return;
            var known = AvailableSources().Select(m => MusicCacheIdentity.Normalize(m.Id)).ToHashSet();
            ShowRows(result.Matches.Where(m => !known.Contains(MusicCacheIdentity.Normalize(m.Id))),
                true, result.ProviderErrors.Count > 0);
        }
        catch (OperationCanceledException) when (search.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!search.IsCancellationRequested) SearchMessage.Text = GetCurrentValue(Keys.LyricsSearchFailed);
        }
        finally
        {
            if (_search == search) _search = null;
        }
    }

    private void OnSourceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SourceFilter.SelectedItem is not SourceOption source) return;
        var rows = source.Namespace is null ? _rows : _rows.Where(row =>
            row.Match.Id.Namespace.Equals(source.Namespace, StringComparison.OrdinalIgnoreCase)).ToArray();
        var count = string.Format(GetCurrentValue(Keys.MatchCandidates), rows.Length);
        CountLabel.Text = SourceTabs.SelectedIndex == 0 && _track.PreferredLyricsId is null
            ? $"{GetCurrentValue(Keys.LyricsAutomaticSource)}  ·  {count}" : count;
        var selected = Matches.SelectedItem as LyricsSearchRow;
        Matches.ItemsSource = rows;
        Matches.SelectedItem = selected is not null && rows.Contains(selected) ? selected :
            rows.FirstOrDefault(row => row.IsCurrent) ?? rows.FirstOrDefault();
    }

    private void ClearPreview()
    {
        _preview?.Cancel();
        _selection = null;
        ApplyButton.IsEnabled = false;
        PreviewText.Text = TimingLabel.Text = "";
        PreviewScroll.Offset = default;
        PreviewMessage.Text = GetCurrentValue(Keys.LyricsPreviewHint);
    }

    private async void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        ClearPreview();
        if (Matches.SelectedItem is not LyricsSearchRow row) return;
        using var preview = new CancellationTokenSource();
        _preview = preview;
        PreviewMessage.Text = GetCurrentValue(Keys.LyricsLoading);
        try
        {
            var result = !row.IsSearch && row.IsCurrent && _current is not null
                ? _current
                : await Task.Run(() => _service.PreviewAsync(row.Match, preview.Token), preview.Token);
            if (preview.IsCancellationRequested) return;
            if (result.Lyrics is not { } lyrics)
            {
                PreviewMessage.Text = GetCurrentValue(Keys.LyricsPreviewFailed);
                return;
            }

            PreviewMessage.Text = "";
            var lines = LyricsDocument.Create(lyrics);
            var features = new List<string> { GetCurrentValue(lyrics.IsWordSynchronized ? Keys.LyricsWordTiming :
                lines.Any(l => l.Main.EffectiveStartTimeMs.HasValue) ? Keys.LyricsLineTiming : Keys.LyricsPlainText) };
            if (lines.Any(l => l.Translation.Count > 0)) features.Add(GetCurrentValue(Keys.TranslationLabel));
            if (lines.Any(l => l.Romanization.Count > 0)) features.Add(GetCurrentValue(Keys.RomanizationLabel));
            TimingLabel.Text = string.Join(" · ", features);
            PreviewText.Text = string.Join(Environment.NewLine, lines.Select(l => l.Main)
                .Where(l => !string.IsNullOrWhiteSpace(l.Text)).Select(l => l.EffectiveStartTimeMs is { } ms
                    ? $"{LyricsSearchRow.FormatTime(TimeSpan.FromMilliseconds(ms))}    {l.Text}" : l.Text));
            if (string.IsNullOrWhiteSpace(PreviewText.Text)) PreviewText.Text = lyrics.Text;
            _selection = result with { ResolvedId = row.Match.Id };
            ApplyButton.IsEnabled = true;
        }
        catch (OperationCanceledException) when (preview.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!preview.IsCancellationRequested) PreviewMessage.Text = GetCurrentValue(Keys.LyricsPreviewFailed);
        }
        finally
        {
            if (_preview == preview) _preview = null;
        }
    }

    private void OnApply(object? sender, RoutedEventArgs e)
    {
        if (_selection is not null) Close(new LyricsChoice(_selection));
    }

    private void OnAutomatic(object? sender, RoutedEventArgs e) => Close(new LyricsChoice(null));
    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
