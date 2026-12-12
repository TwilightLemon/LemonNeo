using Avalonia.Controls;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.Views.Library;

public partial class PlaylistFolderDialog : Window
{
    public PlaylistFolderDialog() => InitializeComponent();

    internal PlaylistFolderDialog(string? current, IEnumerable<string> folders) : this()
    {
        FolderName.Text = current;
        var paths = folders.SelectMany(path =>
        {
            var parts = path.Split(" / ");
            return Enumerable.Range(1, parts.Length).Select(n => string.Join(" / ", parts.Take(n)));
        }).Distinct().Order(StringComparer.CurrentCultureIgnoreCase);
        Options.ItemsSource = paths.Prepend(LanguageManager.GetCurrentValue(LanguageManager.Keys.NoFolder)).ToArray();
        Options.SelectionChanged += (_, _) => FolderName.Text = Options.SelectedIndex == 0 ? "" : Options.SelectedItem as string;
        CancelButton.Click += (_, _) => Close();
        SaveButton.Click += (_, _) => Close(FolderName.Text ?? "");
        Opened += (_, _) => FolderName.Focus();
    }
}
