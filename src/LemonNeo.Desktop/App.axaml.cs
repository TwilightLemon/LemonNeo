using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.Views.Shell;
using LemonNeo.Hosting;
using OpenDevTools.Avalonia;

namespace LemonNeo.Desktop;

public class App : Avalonia.Application
{
    private NativeMenuItem? _about;

    /// <summary>Set by <see cref="Program"/> so later launches can show this instance's window.</summary>
    internal static SingleInstanceGuard? SingleInstance { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        if (OperatingSystem.IsMacOS())
        {
            // Supply the application menu before Avalonia adds the standard Services, Hide and Quit items.
            _about = new NativeMenuItem { IsEnabled = false };
            _about.Bind(NativeMenuItem.HeaderProperty, LanguageManager.Instance.AboutLemonNeo);
            NativeMenu.SetMenu(this, new NativeMenu { _about });
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Use platform window controls, menus, file pickers, and font fallback.
            var paths = AppHost.CreateDefaultPaths();
            var window = new MainWindow();
            desktop.MainWindow = window;
            var applicationService = new DesktopApplicationService(this, window, paths);
            DesktopApplicationMenu? menu = null;
            DesktopLifetimeService? lifetime = null;

            async Task ShutdownAsync()
            {
                if (_about is not null) _about.IsEnabled = false;
                menu?.Dispose();
                menu = null;
                try
                {
                    await applicationService.DisposeAsync();
                }
                catch (Exception exception)
                {
                    Trace.WriteLine($"Desktop shutdown failed: {exception}");
                }
            }

            async Task InitializeAsync()
            {
                if (!await applicationService.InitializeAsync())
                {
                    desktop.Shutdown();
                    return;
                }

                if (lifetime is not null && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
                {
                    menu = new DesktopApplicationMenu(this, lifetime, applicationService.ViewModel.Playback,
                        applicationService.Text, applicationService.Shortcuts, window,
                        OperatingSystem.IsWindows());
                    if (_about is not null)
                    {
                        _about.Command = new AsyncRelayCommand(async () =>
                        {
                            lifetime.ShowMainWindow();
                            await applicationService.ViewModel.Navigation.ShowAboutAsync();
                        });
                        _about.IsEnabled = true;
                    }
                }
            }

            lifetime = new DesktopLifetimeService(desktop, window, applicationService.KeepRunningOnClose,
                InitializeAsync, ShutdownAsync, this.TryGetFeature<IActivatableLifetime>(),
                applicationService.PrepareForBackground);

            // A second launch asks this instance to surface its window; it may arrive before the
            // window is ready, in which case the guard replays it once this handler is registered.
            SingleInstance?.SetActivationHandler(() => Dispatcher.UIThread.Post(lifetime.ShowMainWindow));
        }

        base.OnFrameworkInitializationCompleted();

#if DEBUG
        this.AttachDevTools();
#endif
    }
}
