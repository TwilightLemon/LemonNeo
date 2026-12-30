using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LemonNeo.Desktop.ViewModels.Lyrics;

namespace LemonNeo.Desktop.Views.Lyrics;

public partial class LyricEffectsWindow : Window
{
    private readonly DispatcherTimer _hideControls = new();
    private bool _keyboardNavigation;
    private long? _seekingRequest;
    private WindowState _restoreState = WindowState.Normal;

    public LyricEffectsWindow()
    {
        InitializeComponent();
        Toolbar.SizeChanged += UpdateOverlayInsets;
        PlaybackBar.SizeChanged += UpdateOverlayInsets;
        LyricsTimeline.AnimationFailed += (_, _) => (DataContext as LyricEffectsViewModel)?.OnAnimationFailed();
        PropertyChanged += (_, change) =>
        {
            if (change.Property != WindowStateProperty) return;
            var full = WindowState == WindowState.FullScreen;
            LyricsTimeline.IsImmersive = ExitFullScreenButton.IsVisible = full;
            FullScreenButton.IsVisible = !full;
            if (StageRoot.Classes.Contains("revealed")) RevealControls();
        };
        _hideControls.Tick += (_, _) =>
        {
            if (_seekingRequest is not null || AnimationMenu?.IsOpen == true ||
                LyricsSettingsButton.Flyout?.IsOpen == true) return;
            _hideControls.Stop();
            if (Toolbar.IsPointerOver || PlaybackBar.IsPointerOver ||
                _keyboardNavigation && (Toolbar.IsKeyboardFocusWithin || PlaybackBar.IsKeyboardFocusWithin)) return;
            StageRoot.Classes.Remove("revealed");
        };
        StageRoot.PointerEntered += (_, _) => RevealControls();
        StageRoot.PointerExited += (_, _) => ScheduleHide(TimeSpan.FromMilliseconds(180));
        AddHandler(PointerMovedEvent, (_, _) =>
        {
            _keyboardNavigation = false;
            RevealControls();
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            _keyboardNavigation = false;
            RevealControls();
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Timeline.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(Timeline).Properties.IsLeftButtonPressed) StartSeek();
        }, RoutingStrategies.Tunnel);
        Timeline.AddHandler(PointerReleasedEvent, async (_, _) => await FinishSeekAsync(), RoutingStrategies.Bubble, true);
        Timeline.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (IsSeekKey(e.Key)) StartSeek();
        }, RoutingStrategies.Tunnel);
        Timeline.KeyUp += async (_, e) =>
        {
            if (IsSeekKey(e.Key)) await FinishSeekAsync();
        };
        Deactivated += (_, _) => CancelSeek();
        Closed += (_, _) =>
        {
            _hideControls.Stop();
            CancelSeek();
        };
    }

    private void UpdateOverlayInsets(object? sender, SizeChangedEventArgs args) =>
        LyricsTimeline.SetOverlayInsets(Toolbar.Bounds.Height + Toolbar.Margin.Top,
            PlaybackBar.Bounds.Height + PlaybackBar.Margin.Bottom + 6);

    private static bool IsSeekKey(Key key) =>
        key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown;

    private void StartSeek()
    {
        if (DataContext is not LyricEffectsViewModel { Playback.CanSeek: true } vm) return;
        _seekingRequest = vm.Playback.Snapshot.RequestId;
        vm.Playback.IsSeeking = true;
    }

    private async Task FinishSeekAsync()
    {
        if (_seekingRequest is not { } request || DataContext is not LyricEffectsViewModel vm) return;
        _seekingRequest = null;
        try
        {
            if (vm.Playback.CanSeek && vm.Playback.Snapshot.RequestId == request)
                await vm.Playback.SeekAsync(Timeline.Value);
        }
        finally { vm.Playback.EndSeek(); }
    }

    private void CancelSeek()
    {
        if (_seekingRequest is null) return;
        _seekingRequest = null;
        (DataContext as LyricEffectsViewModel)?.Playback.EndSeek();
    }

    private MenuFlyout? AnimationMenu => FlyoutBase.GetAttachedFlyout(AnimationButton) as MenuFlyout;

    private void RevealControls()
    {
        StageRoot.Classes.Set("revealed", true);
        if (WindowState == WindowState.FullScreen) ScheduleHide(TimeSpan.FromSeconds(3));
        else _hideControls.Stop();
    }

    private void ScheduleHide(TimeSpan delay)
    {
        _hideControls.Stop();
        _hideControls.Interval = delay;
        _hideControls.Start();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab)
        {
            _keyboardNavigation = true;
            RevealControls();
        }
        if (e.Key == Key.Escape && AnimationMenu is { IsOpen: true } menu)
            menu.Hide();
        else if (e.Key == Key.Escape && LyricsSettingsButton.Flyout is { IsOpen: true } settings)
            settings.Hide();
        else if (e.Key == Key.F11 || e.Key == Key.Escape && WindowState == WindowState.FullScreen)
            ToggleFullScreen();
        else return;
        e.Handled = true;
    }

    private void OnToggleFullScreen(object? sender, RoutedEventArgs args) => ToggleFullScreen();

    private void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen)
            WindowState = _restoreState;
        else
        {
            _restoreState = WindowState;
            WindowState = WindowState.FullScreen;
        }
    }

    private void OnChooseAnimation(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not LyricEffectsViewModel vm || AnimationMenu is not { IsOpen: false } menu) return;

        // MenuFlyout creates its presenter before Opening. Populate the items before ShowAt.
        menu.Items.Clear();
        var current = vm.Animation;
        menu.Items.Add(new MenuItem
        {
            Header = vm.ClassicName, Command = vm.SelectAnimationCommand,
            ToggleType = MenuItemToggleType.Radio, IsChecked = current is null
        });
        string? previous = null;
        foreach (var option in vm.Animations)
        {
            if (option.PluginId != previous || option.Effect.StartsGroup) menu.Items.Add(new Separator());
            previous = option.PluginId;
            menu.Items.Add(new MenuItem
            {
                Header = option.Effect.Name, Command = vm.SelectAnimationCommand, CommandParameter = option,
                ToggleType = MenuItemToggleType.Radio, IsChecked = ReferenceEquals(option.Effect, current)
            });
        }
        menu.ShowAt(AnimationButton);
    }

    private void OnAnimationOpened(object? sender, EventArgs args)
    {
        if (sender is not MenuFlyout menu) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!menu.IsOpen || menu.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsChecked) is not { } active)
                return;
            active.Focus(NavigationMethod.Directional);
            active.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
}
