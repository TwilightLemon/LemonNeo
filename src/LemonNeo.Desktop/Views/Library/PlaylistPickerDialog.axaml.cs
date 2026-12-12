using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Shell;

namespace LemonNeo.Desktop.Views.Library;

internal record PlaylistChoice(Playlist[] Targets, string? Create, bool AtStart);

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
        var selected = new HashSet<Playlist>();
        var trackIds = tracks.Select(t => t.Id).ToHashSet();
        var rows = new List<(Playlist Target, Grid Row, Button Heart)>();
        AtStart.IsChecked = preferences.InsertAtStart;
        var recent = preferences.RecentPlaylists;
        foreach (var target in shell.EditablePlaylists.OrderBy(p =>
                     Array.IndexOf(recent, p.Id) is var index && index >= 0 ? index : int.MaxValue))
        {
            if (target.Id == moveFrom) continue;
            var count = target.Items.Select(i => i.Track.Id).Distinct().Count(trackIds.Contains);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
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
                Classes = { "ghost" }, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                Padding = new Thickness(8, 4)
            };
            ToolTip.SetTip(name, target.Name);
            name.Click += (_, _) =>
            {
                if (selected.Count == 0) Close(new PlaylistChoice([target], null, AtStart.IsChecked == true));
                else check.IsChecked = check.IsChecked != true;
            };
            var hint = new TextBlock
            {
                Classes = { "caption" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Text = count > 0 ? text.Format(LanguageManager.Keys.AlreadyInList, count) :
                    recent.Contains(target.Id) ? text[LanguageManager.Keys.RecentlyUsed] : target.Items.Count.ToString()
            };
            var heart = new Button
            {
                Content = new Avalonia.Controls.Shapes.Path
                {
                    Data = (Geometry)this.FindResource("Icon.Heart")!, Classes = { "icon", "small" }
                },
                Classes = { "ghost", "compact", "icon", "favorite" }, IsVisible = moveFrom is null
            };
            heart.Classes.Set("active", preferences.FavoritePlaylistId == target.Id);
            AutomationProperties.SetName(heart, text[LanguageManager.Keys.ChooseFavorite]);
            ToolTip.SetTip(heart, text[LanguageManager.Keys.ChooseFavorite]);
            heart.Click += async (_, _) =>
            {
                await shell.SetFavoriteAsync(target);
                foreach (var pair in rows)
                    pair.Heart.Classes.Set("active", shell.Preferences.FavoritePlaylistId == pair.Target.Id);
            };
            Grid.SetColumn(name, 1);
            Grid.SetColumn(hint, 2);
            Grid.SetColumn(heart, 3);
            row.Children.AddRange([check, name, hint, heart]);
            rows.Add((target, row, heart));
            Rows.Children.Add(row);
        }
        void UpdateConfirm()
        {
            Confirm.IsEnabled = selected.Count > 0;
            Confirm.IsVisible = selected.Count > 0 && moveFrom is null;
            ConfirmLabel.Text = text.Format(LanguageManager.Keys.ChooseLists, selected.Count);
        }
        void Filter()
        {
            var query = Search.Text?.Trim() ?? "";
            foreach (var pair in rows)
                pair.Row.IsVisible = pair.Target.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase);
            Create.IsEnabled = query.Length > 0;
            Empty.IsVisible = rows.All(r => !r.Row.IsVisible);
            Empty.Text = text[rows.Count == 0 && moveFrom is not null ? "NoTargetPlaylists" : "NoResults"];
        }
        CancelButton.Click += (_, _) => Close();
        Confirm.Click += (_, _) => Close(new PlaylistChoice(selected.ToArray(), null, AtStart.IsChecked == true));
        Create.Click += (_, _) => Close(new PlaylistChoice(selected.ToArray(), Search.Text!.Trim(), AtStart.IsChecked == true));
        Search.TextChanged += (_, _) => Filter();
        Opened += (_, _) => Search.Focus();
        UpdateConfirm();
        Filter();
    }
}
