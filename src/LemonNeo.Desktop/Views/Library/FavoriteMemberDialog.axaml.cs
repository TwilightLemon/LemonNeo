using Avalonia.Controls;
using LemonNeo.Core.Library;

namespace LemonNeo.Desktop.Views.Library;

public partial class FavoriteMemberDialog : Window
{
    public FavoriteMemberDialog() => InitializeComponent();

    internal FavoriteMemberDialog(IReadOnlyList<PlaylistItem> members) : this()
    {
        Members.ItemsSource = members.Select((item, index) =>
        {
            var track = item.Track;
            var title = string.Join(" · ", new[] { track.Title, string.Join(", ", track.Artists.Select(a => a.Name)),
                track.Album?.Title }.Where(value => !string.IsNullOrWhiteSpace(value)));
            return $"{index + 1}. {title}\n{track.Id}   ·   {item.AddedAt.LocalDateTime:g}";
        }).ToArray();
        Members.SelectionChanged += (_, _) => RemoveButton.IsEnabled = Members.SelectedIndex >= 0;
        CancelButton.Click += (_, _) => Close();
        RemoveButton.Click += (_, _) =>
        {
            if (Members.SelectedIndex >= 0) Close(members[Members.SelectedIndex].Id);
        };
    }
}
