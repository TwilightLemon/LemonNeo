using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LemonNeo.Desktop.Views.Shell;
using Avalonia.Interactivity;
using LemonNeo.Application.Lyrics;
using LemonNeo.Desktop.ViewModels.Lyrics;

namespace LemonNeo.Desktop.Views.Lyrics;

public partial class LyricsView : UserControl
{
    public LyricsView()
    {
        InitializeComponent();
        LyricsTimeline.AnimationFailed += (_, _) => (DataContext as LyricsViewModel)?.OnAnimationFailed();
        SizeChanged += (_, _) => UpdateLayoutMode();
        AnimationButton.SizeChanged += (_, _) => CenterTitle();
        SplitButton.SizeChanged += (_, _) => CenterTitle();
        ImmersionButton.SizeChanged += (_, _) => CenterTitle();
    }

    private MainWindow? _owner;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _owner = TopLevel.GetTopLevel(this) as MainWindow;
        LyricsTimeline.Spectrum = _owner?.LyricSpectrum;
        if (_owner is not null) _owner.LyricBackground.ColorLimitsChanged += OnBackgroundChanged;
        OnBackgroundChanged(null, EventArgs.Empty);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_owner is not null) _owner.LyricBackground.ColorLimitsChanged -= OnBackgroundChanged;
        _owner?.ExitLyricImmersion(this);
        LyricsTimeline.Spectrum = null;
        _owner = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnBackgroundChanged(object? sender, EventArgs e) =>
        LyricsTimeline.SetColorLimits(_owner?.LyricBackground.ColorLimits);

    private void OnToggleImmersion(object? sender, RoutedEventArgs args) => _owner?.ToggleLyricImmersion(this);

    internal void SetImmersive(bool immersive)
    {
        ImmersionButton.IsVisible = CoverArea.IsVisible = !immersive;
        SplitButton.IsVisible = LyricsTimeline.IsImmersive = immersive;
        Grid.SetColumn(LyricsTimeline, immersive ? 0 : 1);
        Grid.SetColumnSpan(LyricsTimeline, immersive ? 2 : 1);
        LyricsTimeline.MaxWidth = immersive ? double.PositiveInfinity : 880;
        UpdateLayoutMode();
    }

    internal bool DismissFlyout()
    {
        var menu = FlyoutBase.GetAttachedFlyout(AnimationButton);
        var flyout = menu is { IsOpen: true } ? menu : LyricsSettingsButton.Flyout;
        if (flyout is not { IsOpen: true }) return false;
        flyout.Hide();
        return true;
    }

    private void OnChooseAnimation(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not LyricsViewModel vm ||
            FlyoutBase.GetAttachedFlyout(AnimationButton) is not MenuFlyout menu || menu.IsOpen) return;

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

    private async void OnSearchLyrics(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LyricsViewModel { IsStopped: false } vm ||
            TopLevel.GetTopLevel(this) is not Window owner) return;
        var playback = vm.Playback.Snapshot;
        if (PlaybackLyricsService.GetSearchTrack(playback) is not { } track) return;
        var dialog = new LyricsSearchDialog(vm.LyricsSearch, track, vm.CurrentLyrics, playback.CurrentPlaylistEntry is not null);
        void CheckTrack(object? _, EventArgs args)
        {
            var current = vm.Playback.Snapshot;
            if (current.RequestId != playback.RequestId || current.CurrentQueueItemId != playback.CurrentQueueItemId ||
                current.CurrentTrack?.Id != track.Id || vm.IsStopped) dialog.Close();
        }

        vm.Playback.MetadataChanged += CheckTrack;
        vm.Playback.StateChanged += CheckTrack;
        try
        {
            if (await dialog.ShowDialog<LyricsChoice?>(owner) is { } choice)
                await vm.SelectLyricsAsync(playback.RequestId, choice.Selection);
        }
        finally
        {
            vm.Playback.MetadataChanged -= CheckTrack;
            vm.Playback.StateChanged -= CheckTrack;
        }
    }

    private void CenterTitle()
    {
        // Reserve equal space on both sides when possible, then let the title trim in narrow windows.
        var buttons = (AnimationButton.IsVisible ? AnimationButton.Bounds.Width : 0) +
                      (SplitButton.IsVisible ? SplitButton : ImmersionButton).Bounds.Width + 88;
        LyricsHeader.ColumnDefinitions[0].Width = new GridLength(Math.Clamp(buttons, 44, Math.Max(44, (Bounds.Width - 180) / 2)));
    }

    private void UpdateLayoutMode()
    {
        ImmersionLabel.IsVisible = Bounds.Width >= 740;
        CenterTitle();
        var size = Math.Clamp(Math.Min(Bounds.Width * .36, Bounds.Height * .7), 180, 512);
        NowPlayingCover.Width = NowPlayingCover.Height = size;
    }
}
