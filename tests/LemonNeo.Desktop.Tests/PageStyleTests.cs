using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LemonNeo.Core.Playback;
using LemonNeo.Desktop.Controls.Lyrics;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Metadata;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;
using LemonNeo.Desktop.Views.Metadata;
using LemonNeo.Desktop.Views.Playback;
using LemonNeo.Desktop.Views.Search;
using LemonNeo.Desktop.Views.Settings;
using LemonNeo.Desktop.Views.Shell;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class PageStyleTests(AvaloniaFixture fixture)
{
    [Fact]
    public Task SettingsDropdownDoesNotInheritThePageInset() => WithPage(() => new SettingsView(), settings =>
    {
        var combo = settings.FindControl<ComboBox>("CloseBehavior")!;
        var page = combo.GetVisualAncestors().OfType<ScrollViewer>().First();
        Assert.True(page.Padding.Bottom > 0);
        combo.IsDropDownOpen = true;
        settings.UpdateLayout();
        var item = combo.ContainerFromIndex(0)!;
        var popup = item.GetVisualAncestors().OfType<ScrollViewer>().First();
        Assert.NotSame(page, popup);
        Assert.Equal(0, popup.Padding.Bottom);
        Assert.True(page.AllowAutoHide);
        Assert.True(popup.AllowAutoHide);
    });

    [Fact]
    public Task ListsAndSidebarKeepAutomaticScrollbarHiding() => WithPage(() => new StackPanel
    {
        Children =
        {
            new ListBox(),
            new ListBox { Classes = { "pageScroll" } },
            new ListBox { Classes = { "queueList" } }
        }
    }, panel =>
    {
        var window = Assert.IsType<MainWindow>(TopLevel.GetTopLevel(panel));
        var sidebar = window.FindControl<ListBox>("PlaylistList")!;
        foreach (var list in panel.Children.Cast<ListBox>().Append(sidebar))
        {
            var viewer = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.True(viewer.AllowAutoHide);
            Assert.Equal(ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility);
        }
    });

    [Fact]
    public Task ScrollbarsFollowHoverOnTheirOwnViewport() => WithPage(() => new StackPanel
    {
        Children =
        {
            new ScrollViewer { Height = 120, Content = new Border { Height = 480, Background = Brushes.Transparent } },
            new ListBox { Height = 120, ItemsSource = Enumerable.Range(1, 30).ToArray() }
        }
    }, panel =>
    {
        var window = Assert.IsType<MainWindow>(TopLevel.GetTopLevel(panel));
        var viewers = panel.GetVisualDescendants().OfType<ScrollViewer>().ToArray();
        Assert.Equal(2, viewers.Length);
        foreach (var viewer in viewers)
        {
            var bar = viewer.GetVisualDescendants().OfType<ScrollBar>()
                .Single(b => b.Orientation == Orientation.Vertical);
            window.MouseMove(viewer.TranslatePoint(new Point(40, 40), window)!.Value);
            Assert.True(bar.IsVisible);
            Assert.Equal(1, bar.Opacity);
            Assert.True(bar.IsHitTestVisible);
            window.MouseMove(new Point(20, 80));
            Assert.Equal(0, bar.Opacity);
            Assert.False(bar.IsHitTestVisible);
            Assert.True(viewer.AllowAutoHide);
        }
    });

    [Fact]
    public Task LyricsKeepScrollingWithoutShowingTheScrollbarAfterModeChanges() =>
        WithPage(() => new LyricsPresenter(), lyrics =>
        {
            var viewer = lyrics.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.Equal(ScrollBarVisibility.Hidden, viewer.VerticalScrollBarVisibility);
            lyrics.VisibleLineCount = 2;
            Assert.Equal(ScrollBarVisibility.Disabled, viewer.VerticalScrollBarVisibility);
            lyrics.VisibleLineCount = 0;
            Assert.Equal(ScrollBarVisibility.Hidden, viewer.VerticalScrollBarVisibility);
        });

    [Fact]
    public Task OnlyPageListsWithoutFixedFootersReservePlaybackSpace() =>
        WithPage(() => new ListBox { ItemsSource = new[] { "One", "Two" } }, list =>
        {
            var presenter = list.GetVisualDescendants().OfType<ItemsPresenter>().First();
            Assert.Equal(0, presenter.Margin.Bottom);
            list.Classes.Add("pageScroll");
            Assert.True(presenter.Margin.Bottom > 0);
            list.Classes.Add("hasFooter");
            Assert.Equal(0, presenter.Margin.Bottom);
            list.Classes.Remove("hasFooter");
            Assert.True(presenter.Margin.Bottom > 0);
        });

    [Fact]
    public Task TrackListKeepsItsRowTemplateAndSelectionState() => WithPage(() => new SearchView(), search =>
    {
        using var text = new LocalizationService();
        var list = search.FindControl<ListBox>("TrackList")!;
        var row = new TrackRow(new() { Id = new("test", "one"), Title = "One" }, 1, text);
        list.IsVisible = true;
        list.ItemsSource = new[] { row };
        search.UpdateLayout();
        var item = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        Assert.Contains(item.GetVisualDescendants().OfType<TextBlock>(), label => label.Text == row.Title);
        Assert.True(list.GetVisualDescendants().OfType<ItemsPresenter>().First().Margin.Bottom > 0);
        row.IsMarked = true;
        Assert.Contains("marked", item.Classes);
    });

    [Fact]
    public Task TrackDetailsRemoveWholeRecordingsAndNeverExposeIndividualIdInputs() =>
        WithPage(() => new TrackEditorView(), page =>
        {
            using var text = new LocalizationService();
            var track = new Core.Music.Track
            {
                Id = new("local", "song"), Title = "Song",
                PreferredLyricsId = new("qqmusic", "256080893", "song-id"),
                ExternalIdentities =
                [
                    new([new("qqmusic", "256080893", "song-id"), new("qqmusic", "004JF8VZ3W3BHc", "song-mid")]),
                    new([new("netease", "1432456851", "song-id")]),
                    new([new("netease", "1432459913", "song-id")])
                ]
            };
            var editor = new TrackEditorViewModel(track, text);
            Assert.Contains("256080893", editor.PreferredLyricsSource);
            var section = page.FindControl<ContentControl>("ExternalIdentitiesEditor")!;
            section.Content = editor;
            page.UpdateLayout();
            var controls = section.GetVisualDescendants().ToArray();
            Assert.Empty(controls.OfType<TextBox>());
            var buttons = controls.OfType<Button>().ToArray();
            Assert.Equal(3, buttons.Length);
            Assert.Equal(track.ExternalIds.Select(id => id.Value), controls.OfType<SelectableTextBlock>().Select(t => t.Text));
            Assert.Single(controls.OfType<TextBlock>(), block => block.Text == "qqmusic");
            Assert.Equal(2, controls.OfType<TextBlock>().Count(block => block.Text == "netease"));
            Assert.Same(editor.RemoveExternalIdentityCommand, buttons[0].Command);
            buttons[0].Command!.Execute(buttons[0].CommandParameter);
            page.UpdateLayout();
            Assert.Equal(track.ExternalIdentities.Skip(1), editor.Build().ExternalIdentities);
            var remaining = section.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.Equal(2, remaining.Length);
            foreach (var button in remaining) button.Command!.Execute(button.CommandParameter);
            page.UpdateLayout();
            Assert.Empty(editor.Build().ExternalIdentities);
            Assert.Equal(text[LanguageManager.Keys.LyricsAutomaticSource], editor.PreferredLyricsSource);
            Assert.Empty(section.GetVisualDescendants().OfType<Button>());
            Assert.Contains(section.GetVisualDescendants().OfType<TextBlock>(),
                block => block.IsVisible && block.Text == text[LanguageManager.Keys.NoExternalIdentities]);
        });

    [Fact]
    public Task EditorTemplatesStayLocalToTheEditor() => WithPage(() => new TrackEditorView(), editor =>
    {
        foreach (var key in new[] { "PlaylistOptionTemplate", "MetadataMatchTemplate", "PlaybackSourceTemplate" })
        {
            Assert.True(editor.TryFindResource(key, out _));
            Assert.False(TopLevel.GetTopLevel(editor)!.TryFindResource(key, out _));
        }
    });

    [Fact]
    public Task ExpandersShareTheSameLayoutInPagesAndDialogs() => WithPage(() => new SettingsView(), settings =>
    {
        var tabs = settings.GetVisualDescendants().OfType<TabControl>().First();
        tabs.SelectedIndex = 1;
        settings.UpdateLayout();
        var advanced = Assert.Single(settings.GetVisualDescendants().OfType<Expander>());
        var dialog = new EqualizerDialog();
        dialog.Show();
        try
        {
            var effects = dialog.GetVisualDescendants().OfType<Expander>().ToList();
            Assert.Equal(2, effects.Count);
            foreach (var expander in effects.Append(advanced))
            {
                Assert.Equal(HorizontalAlignment.Stretch, expander.HorizontalAlignment);
                Assert.Equal(HorizontalAlignment.Stretch, expander.HorizontalContentAlignment);
                Assert.Equal(expander.FindResource("Radius.Control"), expander.CornerRadius);
                Assert.Equal(new Thickness(16), expander.Padding);
                Assert.Equal(default, Assert.IsAssignableFrom<Control>(expander.Content).Margin);
            }
        }
        finally
        {
            dialog.Close();
        }
    });

    [Fact]
    public Task SharedControlDefaultsApplyWithoutViewClasses() => WithPage(() => new StackPanel
    {
        Children = { new ComboBox(), new SelectableTextBlock(), new ProgressBar { IsIndeterminate = true } }
    }, panel =>
    {
        var combo = Assert.IsType<ComboBox>(panel.Children[0]);
        Assert.Equal(HorizontalAlignment.Stretch, combo.HorizontalAlignment);
        Assert.Equal(HorizontalAlignment.Stretch, combo.HorizontalContentAlignment);
        Assert.Equal(TextWrapping.Wrap, Assert.IsType<SelectableTextBlock>(panel.Children[1]).TextWrapping);
        Assert.Equal(3, panel.Children[2].Height);
    });

    [Fact]
    public Task StepperTemplateFollowsButtonVisibility() => WithPage(() => new StackPanel
    {
        Children = { new NumericUpDown { ShowButtonSpinner = false }, new NumericUpDown() }
    }, panel =>
    {
        var spinners = panel.GetVisualDescendants().OfType<ButtonSpinner>().ToArray();
        Assert.Equal(2, spinners.Length);
        Assert.DoesNotContain(spinners[0].GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("stepper"));
        Assert.Contains(spinners[1].GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("stepper"));
    });

    [Fact]
    public Task QualityPopupHighlightsTheCurrentTierAndKeepsEachCommandParameter() =>
        WithPage(() => new Border(), page =>
        {
            var window = Assert.IsType<MainWindow>(TopLevel.GetTopLevel(page));
            var popup = window.FindControl<Popup>("SourceDetailsPopup")!;
            var options = window.FindControl<ItemsControl>("TrackQualityOptions")!;
            var current = new TrackQualityOption(7, AudioQuality.Lossless, "Lossless", "CD quality", true);
            var alternative = new TrackQualityOption(7, AudioQuality.High, "High", "320 kbps", false);
            var details = window.FindControl<Expander>("SourceTechnicalDetails")!;
            options.ItemsSource = new TrackQualityOption[]
            {
                current, alternative, new(7, AudioQuality.HiRes, "Hi-Res", "High resolution", false),
                new(7, AudioQuality.Automatic, "Automatic", "Best available", false),
                new(7, AudioQuality.Medium, "Medium", "192 kbps", false),
                new(7, AudioQuality.Low, "Low", "128 kbps", false)
            };
            Assert.IsType<StackPanel>(options.Parent).IsVisible = true;
            popup.IsOpen = true;
            try
            {
                options.UpdateLayout();
                var buttons = options.GetVisualDescendants().OfType<Button>().ToArray();
                Assert.Equal(6, buttons.Length);
                Assert.False(details.IsExpanded);
                Assert.All(buttons, button => Assert.True(button.Bounds.Width > 0));
                Assert.Equal(buttons[0].TranslatePoint(default, options)!.Value.Y,
                    buttons[2].TranslatePoint(default, options)!.Value.Y);
                Assert.True(buttons[3].TranslatePoint(default, options)!.Value.Y >
                            buttons[0].TranslatePoint(default, options)!.Value.Y);
                Assert.Same(current, buttons[0].CommandParameter);
                Assert.Contains("primary", buttons[0].Classes);
                Assert.Same(alternative, buttons[1].CommandParameter);
                Assert.DoesNotContain("primary", buttons[1].Classes);
                details.IsExpanded = true;
                details.UpdateLayout();
                Assert.True(window.FindControl<SelectableTextBlock>("PlaybackSourceLocation")!.IsEffectivelyVisible);
            }
            finally { popup.IsOpen = false; }
            Assert.False(details.IsExpanded);
        });

    [Fact]
    public Task SidebarSplitterRetainsKeyboardResizing() => WithPage(() => new Border(), page =>
    {
        var window = Assert.IsType<MainWindow>(TopLevel.GetTopLevel(page));
        var splitter = window.FindControl<GridSplitter>("SidebarSplitter")!;
        var width = window.CaptureLayout(new()).SidebarWidth;
        splitter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
        Assert.True(window.CaptureLayout(new()).SidebarWidth > width);
    });

    private async Task WithPage<T>(Func<T> create, Action<T> verify) where T : Control
    {
        await fixture.Session.Dispatch(() =>
        {
            var window = new MainWindow();
            var page = create();
            window.FindControl<ContentControl>("PageContent")!.Content = page;
            window.Show();
            try
            {
                verify(page);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }
}
