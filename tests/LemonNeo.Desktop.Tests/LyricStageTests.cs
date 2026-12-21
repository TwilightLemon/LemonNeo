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
using LemonNeo.Desktop.Utils;
using LemonNeo.Desktop.ViewModels.Shell;
using LemonNeo.Desktop.Views.Lyrics;
using LemonNeo.Desktop.Views.Shell;
using Vector3 = System.Numerics.Vector3;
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ContrastIncludesBothOpacityFactorsAndTheLocalSurface(bool dark)
    {
        var paper = dark ? Colors.Black : Colors.White;
        var ink = dark ? Colors.White : Colors.Black;
        Assert.Equal(0, LyricContrast.Backing(dark, paper).A);
        foreach (var color in new[] { Colors.White, Colors.Black, Colors.Yellow, Colors.HotPink, Colors.Silver })
        {
            var tint = LyricContrast.Backing(dark, color);
            var background = ThemePalette.Mix(color, paper, tint.A / 255d);
            var brush = Assert.IsAssignableFrom<ISolidColorBrush>(LyricContrast.Text(dark));
            var visible = ThemePalette.Mix(background, ink, brush.Color.A / 255d * .92 * .96);
            Assert.True(ThemePalette.Contrast(visible, background) >= 4.5);
        }
    }

    [Fact]
    public Task ReadabilityRespondsToArtworkAndThemeWithoutChangingDesktopBrushes() => fixture.Session.Dispatch(() =>
    {
        var dark = Brush.Parse("#90FEFEFE");
        var light = Brush.Parse("#90000000");
        var presenter = new LyricsPresenter { IsMainPage = true, MeshEnabled = true, UnreachedBrush = dark };
        presenter.SetColorLimits(new MeshColorLimits(Vector3.Zero, Vector3.Zero));
        Assert.Equal(0, presenter.ReadingTint.A);
        presenter.UnreachedBrush = light;
        Assert.True(presenter.ReadingTint.A > 0);
        Assert.Equal(255, presenter.ReadingTint.R);
        presenter.MeshEnabled = false;
        Assert.Equal(0, presenter.ReadingTint.A);
        presenter.MeshEnabled = true;
        presenter.IsMainPage = false;
        Assert.Equal(0, presenter.ReadingTint.A);
        Assert.Same(light, presenter.UnreachedBrush);
    }, CancellationToken.None);

    [Fact]
    public Task MutableThemeBrushReevaluatesContrastDuringPlayback() => fixture.Session.Dispatch(() =>
    {
        var ink = new SolidColorBrush(Colors.White);
        var presenter = new LyricsPresenter { IsMainPage = true, MeshEnabled = true, UnreachedBrush = ink };
        presenter.SetColorLimits(new MeshColorLimits(Vector3.Zero, Vector3.Zero));
        var window = new Window { Content = presenter };
        window.Show();
        try
        {
            Assert.Equal(0, presenter.ReadingTint.A);
            ink.Color = Colors.Black;
            Assert.True(presenter.ReadingTint.A > 0);
            ink.Color = Colors.White;
            Assert.Equal(0, presenter.ReadingTint.A);
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Fact]
    public Task HitAreasFollowThePaintedLineAndClearOnDetach() => WithEffects(effects =>
    {
        var presenter = new LyricsPresenter
        {
            IsMainPage = true, IsStopped = false, PositionMilliseconds = 1250, FontSize = 26,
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
    public Task StylesShareSelectionAndPreserveBrowsingAndAuxiliaryText() => WithEffects(effects =>
    {
        var presenter = new LyricsPresenter
        {
            IsMainPage = true, IsStopped = false, PositionMilliseconds = 12000, FontSize = 27,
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
            IsMainPage = true, IsStopped = false, PositionMilliseconds = 2500, FontSize = 48,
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
            IsMainPage = true, IsStopped = false, PositionMilliseconds = 26200, FontSize = 34,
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
            await using var session = HeadlessUnitTestSession.StartNew(typeof(App));
            await session.Dispatch<bool>(async () =>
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
                        Assert.Equal(installed, page.FindControl<Button>("AnimationButton")!.IsVisible);
                        Assert.True(page.FindControl<Border>("CoverArea")!.IsVisible);
                        if (launch == 0)
                        {
                            var orbit = shell.Lyrics.Animations.Single(a => a.Effect.Id == 8);
                            shell.Lyrics.SelectAnimationCommand.Execute(orbit);
                        }

                        var saved = settings.Get<LyricsPreferences>();
                        Assert.Equal(PluginId, saved.AnimationPlugin);
                        Assert.Equal(8, saved.AnimationStyle);
                        var presenter = page.FindControl<LyricsPresenter>("LyricsTimeline")!;
                        Assert.Equal(installed ? 8 : null, presenter.Animation?.Id);
                        window.ToggleLyricImmersion(page);
                        Assert.Equal(WindowState.FullScreen, window.WindowState);
                        window.ToggleLyricImmersion(page);
                        Assert.Equal(WindowState.Normal, window.WindowState);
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
            IsMainPage = true, IsStopped = false, PositionMilliseconds = 250, FontSize = 24,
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
    public async Task MenuAndImmersionDoNotNavigateOrPersistWindowState()
    {
        using var paths = new TestPaths { InstalledPlugins = InstalledPlugins };
        var proxy = HttpClient.DefaultProxy;
        try
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(App));
            await session.Dispatch<bool>(async () =>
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
                    Assert.Null(shell.Lyrics.Animation);
                    var button = page.FindControl<Button>("AnimationButton")!;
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
                    Assert.Equal(2, shell.Lyrics.Animation?.Id);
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
                    Assert.Equal(1, shell.Lyrics.Animation?.Id);
                    Assert.Equal(PluginId, settings.Get<LyricsPreferences>().AnimationPlugin);
                    var normal = window.CaptureLayout(new());
                    window.ToggleLyricImmersion(page);
                    Assert.Equal(WindowState.FullScreen, window.WindowState);
                    Assert.False(page.FindControl<Border>("CoverArea")!.IsVisible);
                    Assert.Equal(normal, window.CaptureLayout(new()));
                    Click(button);
                    Assert.True(menu.IsOpen);
                    Assert.True(menu.Items.OfType<MenuItem>().Last().IsChecked);
                    window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                    Assert.False(menu.IsOpen);
                    Assert.Equal(WindowState.FullScreen, window.WindowState);
                    window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                    Assert.Equal(WindowState.Normal, window.WindowState);
                    Assert.False(shell.IsLyricsExpanded);
                    shell.ToggleLyricsExpandedCommand.Execute(null);
                    window.ToggleLyricImmersion(page);
                    window.ToggleLyricImmersion(page);
                    Assert.True(shell.IsLyricsExpanded);
                    window.WindowState = WindowState.Maximized;
                    window.ToggleLyricImmersion(page);
                    Assert.True(window.CaptureLayout(new()).IsMaximized);
                    window.PrepareForBackground();
                    Assert.Equal(WindowState.Maximized, window.WindowState);
                    window.WindowState = WindowState.Normal;
                    window.ToggleLyricImmersion(page);
                    window.WindowState = WindowState.Normal;
                    Assert.True(page.FindControl<Border>("CoverArea")!.IsVisible);
                    Assert.Equal(history, nav.HistoryEntryCount);
                    window.ToggleLyricImmersion(page);
                    await nav.NavigateAsync(DesktopRoutes.Settings);
                    Assert.Equal(WindowState.Normal, window.WindowState);
                    await nav.GoBackAsync();
                    var restored = Assert.IsType<LyricsView>(nav.Host.Child);
                    Assert.NotSame(page, restored);
                    Assert.True(restored.FindControl<Border>("CoverArea")!.IsVisible);
                    Assert.Equal(1, restored.FindControl<LyricsPresenter>("LyricsTimeline")!.Animation?.Id);
                    Assert.False(shell.IsLyricsExpanded);
                    await nav.GoForwardAsync();
                    Assert.True(nav.IsSettings);
                    settings.Apply<LyricsPreferences>(p => p with { AnimationStyle = 909, FontSize = 36 });
                    Assert.Null(shell.Lyrics.Animation);
                    Assert.Equal(36, shell.Lyrics.LyricFontSize);
                }
                finally { window.Close(); }
                return true;
            }, CancellationToken.None);
        }
        finally { HttpClient.DefaultProxy = proxy; }
    }
}
