namespace LemonNeo.Desktop.Config;

public sealed record MainWindowPreferences(
    double Width = 1180,
    double Height = 790,
    double SidebarWidth = 230,
    bool IsMaximized = false,
    bool ExitOnClose = false)
{
    public const double MinSidebarWidth = 200;
    private const double MaxSidebarWidth = 420;
    private const double MinContentWidth = 620;

    internal static double SidebarLimit(double windowWidth) =>
        Math.Clamp(windowWidth - MinContentWidth, MinSidebarWidth, MaxSidebarWidth);

    internal static MainWindowPreferences Normalize(MainWindowPreferences value)
    {
        var defaults = new MainWindowPreferences();
        return value with
        {
            Width = double.IsFinite(value.Width) && value.Width > 0 ? value.Width : defaults.Width,
            Height = double.IsFinite(value.Height) && value.Height > 0 ? value.Height : defaults.Height,
            SidebarWidth = double.IsFinite(value.SidebarWidth)
                ? Math.Clamp(value.SidebarWidth, MinSidebarWidth, MaxSidebarWidth)
                : defaults.SidebarWidth
        };
    }
}
