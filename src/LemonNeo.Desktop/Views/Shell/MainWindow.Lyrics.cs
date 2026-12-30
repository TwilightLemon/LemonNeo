using Avalonia.Controls;
using LemonNeo.Desktop.ViewModels.Lyrics;
using LemonNeo.Desktop.ViewModels.Shell;
using LemonNeo.Desktop.Views.Lyrics;

namespace LemonNeo.Desktop.Views.Shell;

public partial class MainWindow
{
    internal LyricEffectsWindow? LyricEffects { get; private set; }

    internal void OpenLyricEffects()
    {
        if (LyricEffects is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        if (DataContext is not MainViewModel vm) return;
        var effects = new LyricEffectsViewModel(vm.SharedContext, vm.Lyrics);
        var window = new LyricEffectsWindow { DataContext = effects };
        LyricEffects = window;
        window.Closed += (_, _) =>
        {
            LyricEffects = null;
            effects.Dispose();
        };
        // An owned window would minimize along with the player.
        window.Show();
    }
}
