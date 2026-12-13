using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using LemonNeo.Desktop.ViewModels.Shell;

namespace LemonNeo.Desktop.Controls.Shared;

/// <summary>Keep headings in the scrolling list, outside selectable and draggable playlist containers.</summary>
public sealed class PlaylistListBox : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        if (item is not PlaylistGroup) return base.NeedsContainerOverride(item, index, out recycleKey);
        recycleKey = typeof(PlaylistGroup);
        return true;
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        item is PlaylistGroup
            ? new ContentPresenter { Focusable = false, IsHitTestVisible = false }
            : base.CreateContainerForItemOverride(item, index, recycleKey);
}
