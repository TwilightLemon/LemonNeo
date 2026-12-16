using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LemonNeo.Application.Lyrics;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Music;
using static LemonNeo.Desktop.Services.LanguageManager;

namespace LemonNeo.Desktop.Views.Lyrics;

internal sealed record LyricsChoice(LyricsLookupResult? Selection);

public sealed record LyricsSearchRow(LyricsMatch Match, bool IsCurrent)
{
    public string Title => Match.Track.Title;
    public string Score => Match.Confidence.ToString("P0");
    public string Source => $"{SourceName}  ·  #{Match.Id.Value}";
    public string SourceName => Match.Id.Namespace.ToLowerInvariant() switch
    {
        MusicIdNamespaces.KugouMusic => GetCurrentValue(Keys.SourceKugou),
        MusicIdNamespaces.QQMusic => GetCurrentValue(Keys.SourceQQMusic),
        MusicIdNamespaces.NeteaseMusic => GetCurrentValue(Keys.SourceNetease),
        _ => Match.Id.Namespace
    };
    public string Duration => FormatTime(Match.Track.Duration);
    public string Description => string.Join(" · ", new[] { Artists(Match.Track), Match.Track.Album?.Title }
        .Where(value => !string.IsNullOrWhiteSpace(value)));

    internal static string Artists(Track track) => string.Join(" / ", track.Artists.Select(a => a.Name));
    internal static string FormatTime(TimeSpan? time) => time is { } t
        ? $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 10:00}" : "";
}

public partial class LyricsSearchDialog : Window
{
    private readonly LyricsService _service = null!;
    private readonly Track _track = null!;
    private readonly LyricsLookupResult? _current;
    private LyricsSearchRow[] _rows = [];
    private CancellationTokenSource? _search;
    private CancellationTokenSource? _preview;
    private LyricsLookupResult? _selection;

    public LyricsSearchDialog() => InitializeComponent();

    internal LyricsSearchDialog(LyricsService service, Track track, LyricsLookupResult? current) : this()
    {
        _service = service;
        _track = track;
        _current = current;
        var manual = current?.IsManual == true;
        TrackLabel.Text = string.Join("  ·  ", new[] { track.Title, LyricsSearchRow.Artists(track) }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        DurationLabel.Text = LyricsSearchRow.FormatTime(track.Duration);
        AutomaticButton.IsVisible = manual;
        SaveHint.Text = GetCurrentValue(manual ? Keys.LyricsManualHint : Keys.LyricsSaveHint);
        Query.Text = MetadataService.GetTrackSearchKeyword(track);
        Opened += async (_, _) =>
        {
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

    private async Task SearchAsync()
    {
        _search?.Cancel();
        _rows = [];
        SourceFilter.ItemsSource = null;
        SourceFilter.IsVisible = false;
        Matches.ItemsSource = null;
        ClearPreview();
        CountLabel.Text = GetCurrentValue(Keys.MatchResults);
        PartialLabel.IsVisible = false;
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
            var currentId = _current?.Lyrics?.SourceId is { } id ? MusicCacheIdentity.Normalize(id) : null;
            _rows = result.Matches.Select(m => new LyricsSearchRow(m, currentId is not null &&
                MusicCacheIdentity.Normalize(m.Id) == currentId)).ToArray();
            var failed = result.ProviderErrors.Count > 0;
            PartialLabel.IsVisible = failed && _rows.Length > 0;
            SearchMessage.Text = _rows.Length > 0 ? "" :
                GetCurrentValue(failed ? Keys.LyricsSearchFailed : Keys.LyricsNoResults);
            var sources = _rows.Select(row => row.SourceName).Distinct().ToArray();
            SourceFilter.IsVisible = sources.Length > 1;
            SourceFilter.ItemsSource = sources.Prepend(GetCurrentValue(Keys.AllSearchSources)).ToArray();
            SourceFilter.SelectedIndex = 0;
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
        if (SourceFilter.SelectedIndex < 0) return;
        var source = SourceFilter.SelectedItem as string;
        var rows = SourceFilter.SelectedIndex == 0 ? _rows :
            _rows.Where(row => row.SourceName == source).ToArray();
        CountLabel.Text = string.Format(GetCurrentValue(Keys.MatchCandidates), rows.Length);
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
            var result = row.IsCurrent && _current is not null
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
            _selection = result;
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
