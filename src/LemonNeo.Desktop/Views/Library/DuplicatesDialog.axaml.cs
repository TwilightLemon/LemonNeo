using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using LemonNeo.Application.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.Views.Library;

public partial class DuplicateRow(DuplicateTrack match, string target, LocalizationService text) : ObservableObject
{
    public int Index => match.Index;
    public string Title => Describe(match.Candidate);
    public string Other => $"{target} · {Describe(match.Existing)}";
    public string Reason => text["Duplicate" + match.Kind];
    [ObservableProperty] private bool _marked = match.Kind == DuplicateKind.Native;

    private static string Describe(Track t) =>
        $"{t.Title} · {string.Join(", ", t.Artists.Select(a => a.Name))} · " +
        $"{(t.Duration is { } duration ? TrackRow.FormatTime(duration) : "—")} · {t.Id}";
}

public partial class DuplicatesDialog : Window
{
    public DuplicatesDialog() => InitializeComponent();

    internal DuplicatesDialog(LocalizationService text, string name, int? incoming,
        Func<KeepTrack, IReadOnlyList<DuplicateTrack>> review) : this()
    {
        DuplicateRow[] rows = [];
        Heading.Text = text[incoming is null ? "RemoveDuplicates" : "SkipDuplicates"];
        Keep.IsVisible = incoming is null;
        Keep.ItemsSource = Enum.GetValues<KeepTrack>().Select(k => text["Keep" + k]).ToArray();
        Keep.SelectedIndex = 0;
        All.IsVisible = incoming is not null;
        All.Click += (_, _) => Close(new HashSet<int>());
        CancelButton.Click += (_, _) => Close();
        Confirm.Click += (_, _) => Close(rows.Where(r => r.Marked).Select(r => r.Index).ToHashSet());
        void Update()
        {
            var count = rows.Count(r => r.Marked);
            AcceptLabel.Text = incoming is { } total
                ? text.Format(LanguageManager.Keys.SkipChecked, total - count)
                : text.Format(LanguageManager.Keys.RemoveChecked, count);
            All.IsVisible = incoming is not null && count > 0;
            if (incoming == count) AcceptLabel.Text = text[LanguageManager.Keys.SkipAll];
            Confirm.IsEnabled = incoming is not null || count > 0;
            if (incoming is not null && count == 0) AcceptLabel.Text = text[LanguageManager.Keys.KeepAll];
        }
        void Refresh()
        {
            rows = review((KeepTrack)Keep.SelectedIndex).Select(m => new DuplicateRow(m, name, text)).ToArray();
            foreach (var row in rows) row.PropertyChanged += (_, _) => Update();
            Matches.ItemsSource = rows;
            Update();
        }
        Keep.SelectionChanged += (_, _) => Refresh();
        Refresh();
    }
}
