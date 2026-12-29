using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LemonNeo.Application.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Shell;

namespace LemonNeo.Desktop.Views.Library;

internal record PlaylistChoice(PlaylistTarget[] Targets, string? Create, bool AtStart);

public partial class PlaylistPickerDialog : Window
{
    public PlaylistPickerDialog() => InitializeComponent();

    internal PlaylistPickerDialog(MainViewModel shell, Track[] tracks, Guid? moveFrom = null) : this()
    {
        var text = shell.SharedContext.Text;
        if (moveFrom is not null)
        {
            Title = Heading.Text = text[LanguageManager.Keys.MoveToPlaylist];
            Confirm.IsVisible = Create.IsVisible = false;
            Search.PlaceholderText = text[LanguageManager.Keys.PlaylistSearch];
        }
        var preferences = shell.Preferences;
        var incoming = new TrackIdentity.Index(tracks);
        var selected = new HashSet<PlaylistTarget>();
        var isLoading = moveFrom is null;
        var linking = false;
        var rows = new List<(PlaylistTarget Target, Grid Row, Button Heart)>();
        void UpdateConfirm()
        {
            Confirm.IsEnabled = !linking && selected.Count > 0;
            Confirm.IsVisible = selected.Count > 0 && moveFrom is null;
            ConfirmLabel.Text = text.Format(LanguageManager.Keys.ChooseLists, selected.Count);
            AtStart.IsVisible = selected.Count == 0 || selected.Any(target => !target.IsOnline);
            AppendOnly.IsVisible = selected.Any(target => target.IsOnline);
        }
        void Filter()
        {
            var query = Search.Text?.Trim() ?? "";
            foreach (var pair in rows)
                pair.Row.IsVisible = pair.Target.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase);
            Create.IsEnabled = !linking && query.Length > 0 && moveFrom is null;
            Empty.IsVisible = !isLoading && rows.All(row => !row.Row.IsVisible);
            Empty.Text = text[rows.Count == 0 && moveFrom is not null ? "NoTargetPlaylists" : "NoResults"];
        }
        void AddRow(PlaylistTarget target)
        {
            var count = target.Playlist is { } existing
                ? existing.Items.Count(item => incoming.Contains(item.Track))
                : 0;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), ColumnSpacing = 2 };
            var check = new CheckBox { MinWidth = 24, IsVisible = moveFrom is null };
            AutomationProperties.SetName(check, target.Name);
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true) selected.Add(target);
                else selected.Remove(target);
                UpdateConfirm();
            };
            var name = new Button
            {
                Content = new TextBlock { Text = target.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 4)
            };
            ToolTip.SetTip(name, target.Name);
            name.Click += (_, _) =>
            {
                if (moveFrom is not null) Close(new PlaylistChoice([target], null, AtStart.IsChecked == true));
                else check.IsChecked = check.IsChecked != true;
            };
            var source = new TextBlock
            {
                Text = shell.TargetSourceName(target), FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (IBrush?)this.FindResource("Brush.AccentText")
            };
            var hint = new TextBlock
            {
                Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center,
                Text = count > 0
                    ? text.Format(LanguageManager.Keys.AlreadyInList, count)
                    : target.Playlist is not null && preferences.RecentPlaylists.Contains(target.Playlist.Id)
                        ? text[LanguageManager.Keys.RecentlyUsed]
                        : (target.Playlist?.Items.Count ?? target.Remote?.TrackCount)?.ToString(text.Culture) ?? "—"
            };
            var heart = new Button
            {
                Content = new Avalonia.Controls.Shapes.Path
                {
                    Data = (Geometry)this.FindResource("Icon.Heart")!, Classes = { "icon", "small" }
                },
                Classes = { "ghost", "compact", "icon", "favorite" }, IsVisible = moveFrom is null
            };
            heart.Classes.Set("active", shell.IsFavoriteTarget(target));
            AutomationProperties.SetName(heart, text[LanguageManager.Keys.ChooseFavorite]);
            ToolTip.SetTip(heart, text[LanguageManager.Keys.ChooseFavorite]);
            heart.Click += async (_, _) =>
            {
                linking = true;
                Rows.IsEnabled = Confirm.IsEnabled = Create.IsEnabled = false;
                try
                {
                    await shell.SetFavoriteTargetAsync(target);
                    foreach (var pair in rows)
                        pair.Heart.Classes.Set("active", shell.IsFavoriteTarget(pair.Target));
                }
                finally
                {
                    linking = false;
                    Rows.IsEnabled = true;
                    UpdateConfirm();
                    Filter();
                }
            };
            Grid.SetColumn(source, 2);
            Grid.SetColumn(name, 1);
            Grid.SetColumn(hint, 3);
            Grid.SetColumn(heart, 4);
            row.Children.AddRange([check, name, source, hint, heart]);
            rows.Add((target, row, heart));
            Rows.Children.Add(row);
        }

        var recent = preferences.RecentPlaylists;
        foreach (var target in shell.GetLibraryTargets()
                     .Where(target => moveFrom is null || !target.IsOnline && target.Id != moveFrom)
                     .OrderBy(target => Array.IndexOf(recent, target.Playlist!.Id) is var index && index >= 0
                         ? index : int.MaxValue))
            AddRow(target);
        AtStart.IsChecked = preferences.InsertAtStart;
        CancelButton.Click += (_, _) => Close();
        Confirm.Click += (_, _) => Close(new PlaylistChoice(selected.ToArray(), null, AtStart.IsChecked == true));
        Create.Click += (_, _) => Close(new PlaylistChoice(selected.ToArray(), Search.Text!.Trim(),
            AtStart.IsChecked == true));
        Search.TextChanged += (_, _) => Filter();
        UpdateConfirm();
        Filter();

        var cancellation = new CancellationTokenSource();
        var closed = false;
        Closed += (_, _) =>
        {
            closed = true;
            cancellation.Cancel();
            cancellation.Dispose();
        };
        Opened += async (_, _) =>
        {
            Search.Focus();
            if (moveFrom is not null) return;
            var loading = new TextBlock
            {
                Classes = { "caption" }, Text = text[LanguageManager.Keys.LoadingOnlinePlaylists]
            };
            Rows.Children.Add(loading);
            try
            {
                var remote = await shell.GetEditableRemoteTargetsAsync(cancellation.Token, provider =>
                {
                    if (!closed) Rows.Children.Add(new TextBlock
                    {
                        Classes = { "caption" }, Text = text.Format(LanguageManager.Keys.OnlinePlaylistsUnavailable, provider)
                    });
                });
                if (closed) return;
                foreach (var target in remote) AddRow(target);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!closed) Rows.Children.Add(new TextBlock { Classes = { "caption" }, Text = error.Message });
            }
            finally
            {
                isLoading = false;
                Rows.Children.Remove(loading);
                if (!closed)
                {
                    UpdateConfirm();
                    Filter();
                }
            }
        };
    }
}
