using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;

namespace LemonNeo.Desktop.Controls.Shared;

internal static class PlaylistMenu
{
    public static MenuItem Item(Control owner, string label, string? icon, Func<Task> action) => new()
    {
        Header = label,
        Icon = icon is null ? null : new Avalonia.Controls.Shapes.Path
        {
            Data = (Geometry)owner.FindResource("Icon." + icon)!,
            Classes = { "icon", "small" }
        },
        Command = new AsyncRelayCommand(action)
    };
}
