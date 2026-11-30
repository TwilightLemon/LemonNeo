using Avalonia;
using Avalonia.Media;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var singleInstance = SingleInstanceGuard.CreateDefault();
        if (!singleInstance.TryAcquire())
        {
            if (singleInstance.NotifyExistingInstanceAsync().GetAwaiter().GetResult())
            {
                singleInstance.Dispose();
                return;
            }

            // The previous owner disappeared before it could be reached; take over instead of
            // silently failing to start.
            if (!singleInstance.TryAcquire())
            {
                singleInstance.Dispose();
                return;
            }
        }

        App.SingleInstance = singleInstance;
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            App.SingleInstance = null;
            singleInstance.Dispose();
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var options = new FontManagerOptions
        {
            DefaultFamilyName = "PingFang SC, Microsoft YaHei UI, Microsoft YaHei"
        };
        if (OperatingSystem.IsWindows())
        {
            options.FontFallbacks =[new FontFallback { FontFamily = new FontFamily("Microsoft YaHei") }];
        }
        else if (OperatingSystem.IsMacOS())
        {
            options.FontFallbacks = [new FontFallback { FontFamily = new FontFamily("PingFang SC") }];
        }
        else if (OperatingSystem.IsLinux())
        {
            options.FontFallbacks = [new FontFallback { FontFamily = new FontFamily("WenQuanYi Micro Hei") }];
        }

        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(options)
            .LogToTrace();
    }
}