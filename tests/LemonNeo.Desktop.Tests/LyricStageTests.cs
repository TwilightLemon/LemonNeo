using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Desktop.Abstractions.Lyrics;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Controls.Backgrounds;
using LemonNeo.Desktop.Controls.Lyrics;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Lyrics;
using LemonNeo.Desktop.ViewModels.Shell;
using LemonNeo.Desktop.Views.Lyrics;
using LemonNeo.Desktop.Views.Shell;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class LyricStageTests(AvaloniaFixture fixture)
{
    private static string InstalledPlugins => Path.Combine(AppContext.BaseDirectory, "lyric-plugins");
    private const string PluginId = "LemonNeo.Plugin.LyricEffects";

    private async Task WithEffects(Action<IReadOnlyList<LyricEffect>> test)
    {
        using var paths = new TestPaths { InstalledPlugins = InstalledPlugins };
        var proxy = HttpClient.DefaultProxy;
        try
        {
            await using var host = new DesktopHost(paths, paths.MusicLibraryDirectory, paths.CacheDirectory, paths);
            await host.InitializeAsync();
            Assert.Empty(host.Plugins.LastReport.Failures);
            var effects = host.GetLyricEffects(System.Globalization.CultureInfo.InvariantCulture)
                .Select(option => option.Effect).ToArray();
            Assert.Equal(new[] { 2, 3, 4, 5, 8, 14, 17, 9, 1 }, effects.Select(effect => effect.Id));
            await fixture.Session.Dispatch(() => test(effects), CancellationToken.None);
        }
        finally { HttpClient.DefaultProxy = proxy; }
    }

    [Fact]
    public Task HitAreasFollowThePaintedLineAndClearOnDetach() => WithEffects(effects =>
    {
        var presenter = new LyricsPresenter
        {
            IsStopped = false, PositionMilliseconds = 1250, FontSize = 26,
            Animation = effects.Single(e => e.Name == "Luminous"),
            Document = new("", Lines: [new("第一句", 0), new("Current", 1000, 3000), new("下一句", 3000)])
        };
        var window = new Window { Content = presenter, Width = 640, Height = 420 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var stage = Assert.Single(presenter.GetVisualDescendants().OfType<LyricStage>());
            // Use an immediate drawing context. DrawingGroup cannot record custom Skia operations.
            using var picture = new RenderTargetBitmap(new PixelSize(640, 420));
            using (var context = picture.CreateDrawingContext()) stage.Render(context);
            Assert.Equal(1, stage.HitLine(new Point(stage.Bounds.Width * .5, stage.Bounds.Height * .5)));
            Assert.Equal(-1, stage.HitLine(new Point(4, 4)));
            presenter.Animation = effects.Single(e => e.Name == "Claddagh");
            using (var context = picture.CreateDrawingContext()) stage.Render(context);
            // Ring layouts publish their hit area along the arc rather than at the centre hub.
            var hit = false;
            for (var y = 6d; y < stage.Bounds.Height && !hit; y += 12)
            for (var x = 6d; x < stage.Bounds.Width; x += 12)
                if (stage.HitLine(new Point(x, y)) == 1)
                {
                    hit = true;
                    break;
                }

            Assert.True(hit, "The rebuilt ring scene must publish a hit region on its painted lyric.");
            window.Content = null;
            Assert.Equal(-1, stage.HitLine(new Point(320, 210)));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task TuneHitTargetsFollowTheBannerInPresenterCoordinates() => WithEffects(effects =>
    {
        using var renderer = effects.Single(effect => effect.Name == "Tune").CreateRenderer();
        var frame = new LyricEffectFrame([new("Moon", 0, 8000)], 0, 1000, 0, 8000,
            null, null, null, null, 1, new Size(960, 540), Typeface.Default, 24, TextAlignment.Center,
            false, false, true, false, default, null, Colors.White, Colors.Gold, Colors.Black, default);
        using var bitmap = new RenderTargetBitmap(new PixelSize(960, 540));
        var targets = new List<(Rect Area, int Index)>();
        Rect TargetAt(double position)
        {
            targets.Clear();
            using var context = bitmap.CreateDrawingContext();
            renderer.Render(context, frame with { PositionMs = position }, [], targets);
            var (area, index) = Assert.Single(targets);
            Assert.Equal(0, index);
            Assert.True(area.Width > 0 && area.Height > 0);
            Assert.True(area.Top >= 0 && area.Bottom < frame.Size.Height / 2);
            Assert.True(area.Left >= 0 && area.Right <= frame.Size.Width);
            return area;
        }

        var first = TargetAt(1000);
        Assert.True(first.Left > frame.Size.Width / 2);
        Assert.True(TargetAt(5000).Left < first.Left);
        Assert.Equal(first, TargetAt(1000));
    });

    [Fact]
    public Task StylesShareSelectionAndPreserveBrowsingAndAuxiliaryText() => WithEffects(effects =>
    {
        var presenter = new LyricsPresenter
        {
            Animation = effects[0], IsStopped = false, PositionMilliseconds = 12000, FontSize = 27,
            Document = new("", Lines: [
                new("First", 0, 10000),
                new("星光落进海里", 10000, 14000, new Dictionary<string, string> { ["zh"] = "Starlight" }, "xing guang"),
                new("Café e\u0301", Words: [new("Ca", 14000, 14600), new("fé e\u0301", 14600, 15700)]),
                new("Last", 15900)])
        };
        var window = new Window { Content = presenter, Width = 700, Height = 450 };
        window.Show();
        try
        {
            var stage = Assert.Single(presenter.GetVisualDescendants().OfType<LyricStage>());
            presenter.Animation = null;
            var current = presenter.GetVisualDescendants().OfType<LyricText>().Single(l => l.Text == "星光落进海里");
            Assert.False(stage.IsVisible);
            foreach (var full in new[] { true, false })
            foreach (var style in effects.Cast<LyricEffect?>().Prepend(null))
            {
                presenter.IsImmersive = full;
                presenter.Animation = style;
                window.UpdateLayout();
                Assert.Equal(style is not null, stage.IsVisible);
                Assert.Equal(1, presenter.CurrentIndex);
                Assert.Equal(.5, current.LineProgress);
                presenter.PositionMilliseconds = 13000;
                Assert.Equal(.75, current.LineProgress);
                presenter.PositionMilliseconds = 11000;
                Assert.Equal(.25, current.LineProgress);
                presenter.PositionMilliseconds = 12000;
            }

            window.MouseWheel(new Point(340, 185), new Vector(0, -1));
            Assert.False(presenter.IsFollowing);
            Assert.False(stage.IsVisible);
            presenter.Animation = effects.Single(e => e.Name == "Luminous");
            Assert.False(stage.IsVisible);
            presenter.FollowCurrentLine();
            Assert.True(stage.IsVisible);
            presenter.PositionMilliseconds = 15100;
            Assert.Equal(2, presenter.CurrentIndex);
            presenter.ReduceMotion = true;
            Assert.Equal("Luminous", presenter.Animation?.Name);
            presenter.Document = new("plain\nlyrics");
            Assert.False(stage.IsVisible);
            presenter.Document = null;
            Assert.False(stage.IsVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task AllScenesRenderWithWrappedWordsAndAnUntimedEnding() => WithEffects(effects =>
    {
        var presenter = new LyricsPresenter
        {
            Animation = effects[0], IsStopped = false, PositionMilliseconds = 2500, FontSize = 48,
            Document = new("", Lines: [
                new("風が吹く", 0, 2900),
                new("雲の向こうへ café e\u0301", Words: [
                    new("雲の", 2000, 2400), new("向こうへ ", 2400, 3400), new("café e\u0301", 3400, 4500)],
                    Romanization: "kumo no mukou e", Translations: new Dictionary<string, string> { ["zh"] = "云的另一边" }),
                new("海边的最后一句", 5000)])
        };
        var window = new Window { Width = 340, Height = 320, Content = presenter };
        window.Show();
        try
        {
            var stage = Assert.Single(presenter.GetVisualDescendants().OfType<LyricStage>());
            var failures = 0;
            stage.Failed += (_, _) => failures++;
            using var bitmap = new RenderTargetBitmap(new PixelSize(340, 320));
            foreach (var style in effects)
            {
                presenter.Animation = style;
                foreach (var ms in new[] { 2500, 5100 })
                {
                    presenter.PositionMilliseconds = ms;
                    window.UpdateLayout();
                    Assert.True(stage.IsVisible);
                    using var context = bitmap.CreateDrawingContext();
                    stage.Render(context);
                    Assert.Equal(0, failures);
                }
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task AllScenesSurviveLongLinesAndBothThemes() => WithEffects(effects =>
    {
        var presenter = new LyricsPresenter
        {
            Animation = effects[0], IsStopped = false, PositionMilliseconds = 26200, FontSize = 34,
            Document = new("", Lines: [
                new("第一句比较短", 0, 3000),
                new("如果这场雨一直下到明天清晨我们还能不能认出彼此", 4000, 10000,
                    new Dictionary<string, string> { ["zh"] = "If this rain keeps falling until tomorrow morning, will we still know each other" }),
                new("A very long English line that has to fit the stage without losing its rhythm", 10400, 17000),
                new("最后一句", 17400)
            ])
        };
        var window = new Window { Width = 960, Height = 540, Content = presenter };
        window.Show();
        try
        {
            var stage = Assert.Single(presenter.GetVisualDescendants().OfType<LyricStage>());
            var failures = 0;
            stage.Failed += (_, _) => failures++;
            using var bitmap = new RenderTargetBitmap(new PixelSize(960, 540));
            foreach (var reduced in new[] { false, true })
            foreach (var dark in new[] { true, false })
            {
                presenter.ReduceMotion = reduced;
                presenter.UnreachedBrush = Brush.Parse(dark ? "#F2F5FF" : "#18202E");
                presenter.ReachedBrush = Brush.Parse(dark ? "#FFD98A" : "#8B4A12");
                presenter.AccentBrush = Brush.Parse(dark ? "#E2B25F" : "#A05E20");
                presenter.CanvasBrush = Brush.Parse(dark ? "#0F1626" : "#F2EFE7");
                foreach (var style in effects)
                {
                    presenter.Animation = style;
                    foreach (var ms in new[] { 5200, 9600, 12000, 17000 })
                    {
                        presenter.PositionMilliseconds = ms;
                        window.UpdateLayout();
                        using var context = bitmap.CreateDrawingContext();
                        stage.Render(context);
                        Assert.Equal(0, failures);
                    }
                }
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public async Task RemovingAndReinstallingThePluginPreservesTheSelectionAcrossRestarts()
    {
        using var paths = new TestPaths();
        var proxy = HttpClient.DefaultProxy;
        try
        {
            await fixture.Session.Dispatch<bool>(async () =>
            {
                for (var launch = 0; launch < 3; launch++)
                {
                    var installed = launch != 1;
                    paths.InstalledPlugins = installed ? InstalledPlugins : null;
                    await using var host = new DesktopHost(paths, paths.MusicLibraryDirectory, paths.CacheDirectory, paths);
                    var settings = host.Settings.ForPackage(PackageNames.Desktop);
                    DesktopPreferences.Register(settings);
                    using var text = new LocalizationService(settings);
                    using var appearance = new AppearanceService(App.Current!, settings);
                    await using var shell = new MainViewModel(host, text, appearance, host.Get<ArtworkService>());
                    await host.InitializeAsync();
                    Assert.Empty(host.Plugins.LastReport.Failures);
                    shell.SharedContext.IsInitialized = true;
                    settings.Apply<AppearancePreferences>(p => p with { ReduceMotion = true });
                    var window = new MainWindow { DataContext = shell };
                    window.Show();
                    try
                    {
                        await shell.Navigation.NavigateAsync(DesktopRoutes.Lyrics);
                        window.UpdateLayout();
                        var page = Assert.IsType<LyricsView>(shell.Navigation.Host.Child);
                        Assert.Null(page.FindControl<Button>("AnimationButton"));
                        Assert.Empty(page.GetVisualDescendants().OfType<LyricStage>());
                        Click(page.FindControl<Button>("OpenLyricEffectsButton")!);
                        var effects = Assert.IsType<LyricEffectsWindow>(window.LyricEffects);
                        Assert.Equal(installed, effects.FindControl<Button>("AnimationButton")!.IsVisible);
                        Assert.True(page.FindControl<Border>("CoverArea")!.IsVisible);
                        if (launch == 0)
                        {
                            var vm = Assert.IsType<LyricEffectsViewModel>(effects.DataContext);
                            var orbit = vm.Animations.Single(a => a.Effect.Id == 8);
                            vm.SelectAnimationCommand.Execute(orbit);
                        }

                        var saved = settings.Get<LyricEffectsPreferences>().Display!;
                        Assert.Equal(PluginId, saved.AnimationPlugin);
                        Assert.Equal(8, saved.AnimationStyle);
                        Assert.Null(page.FindControl<LyricsPresenter>("LyricsTimeline")!.Animation);
                        var presenter = effects.FindControl<LyricsPresenter>("LyricsTimeline")!;
                        Assert.Equal(installed ? 8 : null, presenter.Animation?.Id);
                        Assert.Empty(effects.GetVisualDescendants().OfType<AppleMusicMeshBackground>());
                        Click(effects.FindControl<Button>("FullScreenButton")!);
                        Assert.Equal(WindowState.FullScreen, effects.WindowState);
                        Assert.Equal(WindowState.Normal, window.WindowState);
                        Click(effects.FindControl<Button>("ExitFullScreenButton")!);
                        Assert.Equal(WindowState.Normal, effects.WindowState);
                    }
                    finally { window.Close(); }
                }
                return true;
            }, CancellationToken.None);
        }
        finally { HttpClient.DefaultProxy = proxy; }
    }

    [Fact]
    public Task RendererFailuresReleaseResourcesAndRestoreClassic() => fixture.Session.Dispatch(() =>
    {
        var renderer = new BrokenRenderer();
        var presenter = new LyricsPresenter
        {
            IsStopped = false, PositionMilliseconds = 250, FontSize = 24,
            Document = new("", Lines: [new("First", 0, 2000), new("Next", 2000)]),
            Animation = new LyricEffect(1, "Broken", () => renderer)
        };
        var failures = 0;
        presenter.AnimationFailed += (_, _) => failures++;
        var window = new Window { Width = 640, Height = 480, Content = presenter };
        window.Show();
        try
        {
            window.UpdateLayout();
            var stage = Assert.Single(presenter.GetVisualDescendants().OfType<LyricStage>());
            using var bitmap = new RenderTargetBitmap(new PixelSize(640, 480));
            using (var context = bitmap.CreateDrawingContext()) stage.Render(context);
            Dispatcher.UIThread.RunJobs();
            Assert.False(stage.IsVisible);
            Assert.Equal(1, failures);
            Assert.Equal(1, renderer.Disposals);
            Assert.Equal(-1, stage.HitLine(new Point(10, 10)));
            Assert.Equal(0, presenter.CurrentIndex);
            Assert.True(presenter.IsFollowing);
            presenter.Animation = new LyricEffect(2, "Missing factory", () => throw new InvalidOperationException());
            using (var context = bitmap.CreateDrawingContext()) stage.Render(context);
            Dispatcher.UIThread.RunJobs();
            Assert.False(stage.IsVisible);
            Assert.Equal(2, failures);
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    private sealed class BrokenRenderer : ILyricEffectRenderer
    {
        public int Disposals { get; private set; }

        public void Render(DrawingContext context, in LyricEffectFrame frame, ReadOnlySpan<float> spectrum,
            List<(Rect Area, int Index)> targets)
        {
            targets.Add((new Rect(frame.Size), frame.Index));
            throw new IOException("Test renderer failure.");
        }

        public void Dispose() => Disposals++;
    }

    private static void Click(Control control)
    {
        var root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(control));
        root.UpdateLayout();
        Assert.True(control.Bounds.Width > 24 && control.Bounds.Height > 12, $"{control}: {control.Bounds}");
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseMove(center);
        root.MouseDown(center, MouseButton.Left);
        root.MouseUp(center, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public async Task EffectsWindowSurvivesNavigationAndKeepsFullscreenSeparate()
    {
        using var paths = new TestPaths { InstalledPlugins = InstalledPlugins };
        var proxy = HttpClient.DefaultProxy;
        try
        {
            await fixture.Session.Dispatch<bool>(async () =>
            {
                await using var host = new DesktopHost(paths, paths.MusicLibraryDirectory, paths.CacheDirectory, paths);
                var settings = host.Settings.ForPackage(PackageNames.Desktop);
                DesktopPreferences.Register(settings);
                using var text = new LocalizationService(settings);
                using var appearance = new AppearanceService(App.Current!, settings);
                await using var shell = new MainViewModel(host, text, appearance, host.Get<ArtworkService>());
                await host.InitializeAsync();
                Assert.Empty(host.Plugins.LastReport.Failures);
                Assert.Equal(PluginId, Assert.Single(host.Plugins.Loaded).Manifest.Id);
                shell.SharedContext.IsInitialized = true;
                settings.Apply<AppearancePreferences>(p => p with { ReduceMotion = true });
                var window = new MainWindow { DataContext = shell };
                window.Show();
                try
                {
                    var nav = shell.Navigation;
                    await nav.NavigateAsync(DesktopRoutes.Lyrics);
                    window.UpdateLayout();
                    var page = Assert.IsType<LyricsView>(nav.Host.Child);
                    var history = nav.HistoryEntryCount;
                    var open = page.FindControl<Button>("OpenLyricEffectsButton")!;
                    Click(open);
                    var effects = Assert.IsType<LyricEffectsWindow>(window.LyricEffects);
                    Assert.Null(effects.Owner);
                    var toolbar = effects.FindControl<Border>("Toolbar")!;
                    var playbackBar = effects.FindControl<Border>("PlaybackBar")!;
                    effects.MouseMove(new Point(200, 150));
                    Assert.True(toolbar.IsHitTestVisible);
                    Assert.True(playbackBar.IsHitTestVisible);
                    effects.MouseMove(new Point(-30, -30));
                    await Task.Delay(350);
                    Assert.False(toolbar.IsHitTestVisible);
                    Assert.False(playbackBar.IsHitTestVisible);
                    Assert.Equal(0, toolbar.Opacity);
                    Assert.Equal(0, playbackBar.Opacity);
                    effects.MouseMove(new Point(200, 150));
                    Assert.True(toolbar.IsHitTestVisible);
                    Assert.True(playbackBar.IsHitTestVisible);
                    var vm = Assert.IsType<LyricEffectsViewModel>(effects.DataContext);
                    Assert.Same(shell.Lyrics, vm.Lyrics);
                    Assert.Null(vm.Animation);
                    Assert.NotSame(vm.Timing, shell.Lyrics.Timing);
                    Assert.Same(shell.Playback.TogglePlaybackCommand, effects.FindControl<Button>("PlayPauseButton")!.Command);
                    Assert.Contains(effects.GetVisualDescendants().OfType<Button>(), b => b.Command == shell.Playback.NextCommand);
                    Assert.Contains(effects.GetVisualDescendants().OfType<Button>(), b => b.Command == shell.Playback.PreviousCommand);
                    var mainSettings = settings.Get<LyricsPreferences>();
                    var desktopSettings = settings.Get<DesktopLyricsPreferences>();
                    var settingsButton = effects.FindControl<Button>("LyricsSettingsButton")!;
                    Click(settingsButton);
                    Assert.True(settingsButton.Flyout!.IsOpen);
                    var flyout = Assert.IsType<Flyout>(settingsButton.Flyout);
                    var content = Assert.IsAssignableFrom<Control>(flyout.Content);
                    var slider = content.GetVisualDescendants().OfType<Slider>().Single(c => c.Name == "LyricsFontSizeSlider");
                    slider.Value = 48;
                    vm.Timing.AdvanceCommand.Execute(null);
                    Assert.NotEqual(vm.Timing.Mapping, shell.Lyrics.Timing.Mapping);
                    vm.ShowTranslation = false;
                    vm.ShowRomanization = false;
                    vm.BoldLyrics = true;
                    vm.AlignLeftCommand.Execute(null);
                    Assert.Equal(48, effects.FindControl<LyricsPresenter>("LyricsTimeline")!.FontSize);
                    Assert.Equal(mainSettings, settings.Get<LyricsPreferences>());
                    Assert.Equal(desktopSettings, settings.Get<DesktopLyricsPreferences>());
                    settingsButton.Flyout.Hide();
                    Click(open);
                    Assert.Same(effects, window.LyricEffects);
                    var button = effects.FindControl<Button>("AnimationButton")!;
                    var menu = Assert.IsType<MenuFlyout>(FlyoutBase.GetAttachedFlyout(button));
                    Click(button);
                    Assert.True(menu.IsOpen);
                    var items = menu.Items.OfType<MenuItem>().ToArray();
                    Assert.Equal(10, items.Length);
                    Assert.Equal(10, items.Select(item => item.Header).Distinct().Count());
                    Assert.Single(items, item => item.IsChecked);
                    Assert.Equal(new[] { 0, 2, 3, 4, 5, 8, 14, 17, 9, 1 },
                        items.Select(i => (i.CommandParameter as LyricEffectOption)?.Effect.Id ?? 0));
                    var luminous = items.Single(item =>
                        (item.CommandParameter as LyricEffectOption)?.Effect.Id == 2);
                    Click(luminous);
                    Assert.False(menu.IsOpen);
                    Assert.Equal(2, vm.Animation?.Id);
                    Click(button);
                    var reopened = menu.Items.OfType<MenuItem>().ToArray();
                    var reopenedLuminous = reopened.Single(item =>
                        (item.CommandParameter as LyricEffectOption)?.Effect.Id == 2);
                    Assert.True(reopenedLuminous.IsChecked);
                    var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(reopenedLuminous));
                    var point = reopenedLuminous.TranslatePoint(new Point(40, 15), popup)!.Value;
                    popup.MouseMove(point);
                    for (var i = 0; i < 10; i++) popup.MouseWheel(point, new Vector(0, -3));
                    Dispatcher.UIThread.RunJobs();
                    Click(reopened[^1]);
                    Assert.False(menu.IsOpen);
                    Assert.Equal(1, vm.Animation?.Id);
                    Assert.Equal(PluginId, settings.Get<LyricEffectsPreferences>().Display!.AnimationPlugin);
                    var normal = window.CaptureLayout(new());
                    Click(effects.FindControl<Button>("FullScreenButton")!);
                    Assert.Equal(WindowState.FullScreen, effects.WindowState);
                    Assert.True(effects.FindControl<LyricsPresenter>("LyricsTimeline")!.IsImmersive);
                    Assert.True(page.FindControl<Border>("CoverArea")!.IsVisible);
                    Assert.Null(page.FindControl<LyricsPresenter>("LyricsTimeline")!.Animation);
                    Assert.Equal(normal, window.CaptureLayout(new()));
                    Click(button);
                    Assert.True(menu.IsOpen);
                    void Press(Key key) => effects.RaiseEvent(new KeyEventArgs
                        { RoutedEvent = InputElement.KeyDownEvent, Key = key });
                    Press(Key.Escape);
                    Assert.False(menu.IsOpen);
                    Assert.Equal(WindowState.FullScreen, effects.WindowState);
                    Press(Key.Escape);
                    Assert.Equal(WindowState.Normal, effects.WindowState);
                    Assert.False(shell.IsLyricsExpanded);
                    Assert.Equal(history, nav.HistoryEntryCount);
                    effects.WindowState = WindowState.Maximized;
                    Press(Key.F11);
                    Assert.Equal(WindowState.FullScreen, effects.WindowState);
                    await nav.NavigateAsync(DesktopRoutes.Settings);
                    window.PrepareForBackground();
                    window.Hide();
                    Assert.True(effects.IsVisible);
                    Assert.Equal(WindowState.FullScreen, effects.WindowState);
                    Press(Key.F11);
                    Assert.Equal(WindowState.Maximized, effects.WindowState);
                    window.Show();
                    await nav.GoBackAsync();
                    window.UpdateLayout();
                    var restored = Assert.IsType<LyricsView>(nav.Host.Child);
                    Assert.Null(restored.FindControl<LyricsPresenter>("LyricsTimeline")!.Animation);
                    effects.Close();
                    Assert.Null(window.LyricEffects);
                    Click(restored.FindControl<Button>("OpenLyricEffectsButton")!);
                    var reopenedWindow = Assert.IsType<LyricEffectsWindow>(window.LyricEffects);
                    Assert.NotSame(effects, reopenedWindow);
                    Assert.Equal(1, reopenedWindow.FindControl<LyricsPresenter>("LyricsTimeline")!.Animation?.Id);
                    await nav.GoForwardAsync();
                    Assert.True(nav.IsSettings);
                    settings.Apply<LyricsPreferences>(p => p with { AnimationStyle = 909, FontSize = 36 });
                    var restoredVm = Assert.IsType<LyricEffectsViewModel>(reopenedWindow.DataContext);
                    Assert.Equal(1, restoredVm.Animation?.Id);
                    Assert.Equal(48, restoredVm.LyricFontSize);
                    Assert.False(restoredVm.ShowTranslation);
                    Assert.False(restoredVm.ShowRomanization);
                    Assert.True(restoredVm.BoldLyrics);
                    Assert.True(restoredVm.IsLeftAligned);
                    Assert.Equal(36, shell.Lyrics.LyricFontSize);
                }
                finally { window.Close(); }
                return true;
            }, CancellationToken.None);
        }
        finally { HttpClient.DefaultProxy = proxy; }
    }
}
