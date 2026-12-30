using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.Controls.Navigation;

internal readonly record struct ScrollRegion(int Tab, string Name);

/// <summary>History retains only values. Each mounted view gets its own copy of pending offsets.</summary>
internal sealed record PageViewState(object? Scope, int Tab, IReadOnlyDictionary<ScrollRegion, Vector> Offsets);

internal sealed class PageViewport
{
    private readonly Control _view;
    private readonly object? _savedScope;
    private readonly TabControl? _tabs;
    private readonly Dictionary<ScrollRegion, Vector> _pending;

    private object? Scope => (_view.DataContext as PageViewModel)?.ScrollScope;

    public PageViewport(Control view, PageViewState? saved = null)
    {
        _view = view;
        _savedScope = saved?.Scope;
        _pending = saved is null ? [] : new(saved.Offsets);
        // Only static page tabs opt in. Provider tabs are bound to the provider selected by their model.
        _tabs = view.FindControl<TabControl>("PageTabs");
        if (_tabs is null) return;
        if (saved is { Tab: >= 0 } && saved.Tab < _tabs.ItemCount) _tabs.SelectedIndex = saved.Tab;
        _tabs.SelectionChanged += (_, args) =>
        {
            if (args.Source != _tabs || _pending.Count == 0) return;
            _view.LayoutUpdated -= OnLayoutUpdated;
            _view.LayoutUpdated += OnLayoutUpdated;
        };
    }

    public PageViewState Capture()
    {
        var offsets = Equals(_savedScope, Scope) ? new Dictionary<ScrollRegion, Vector>(_pending) : [];
        if (_tabs is null)
            CaptureRegions(_view, -1, offsets);
        else
        {
            // Hidden TabItem contents can still own offsets even when outside the visual tree.
            for (var i = 0; i < _tabs.ItemCount; i++)
                if (_tabs.Items[i] is TabItem { Content: Control content }) CaptureRegions(content, i, offsets);
        }
        return new(Scope, _tabs?.SelectedIndex ?? -1, offsets);
    }

    private static void CaptureRegions(Control root, int tab, Dictionary<ScrollRegion, Vector> offsets)
    {
        foreach (var (name, viewer) in Regions(root))
            if (viewer.Offset != default) offsets[new(tab, name)] = viewer.Offset;
    }

    public async Task RestoreAsync(Task activation)
    {
        if (_pending.Count == 0) return;
        if (TopLevel.GetTopLevel(_view) is null)
        {
            _view.LayoutUpdated += OnLayoutUpdated;
            return;
        }

        // Ready regions must settle before either the animation or another navigation.
        _view.UpdateLayout();
        if (activation.IsCompleted)
        {
            Apply();
            return;
        }

        var waiting = new Dictionary<ScrollViewer, ScrollRegion>();
        Apply(waiting);
        if (_pending.Count == 0) return;

        // Replacing the content can reset Offset to zero before the next layout. Keep intervening scrolls.
        void OnScrolled(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == ScrollViewer.OffsetProperty && sender is ScrollViewer viewer && viewer.Offset != default)
                _pending[waiting[viewer]] = viewer.Offset;
        }

        // Leaving a page stops its UI work without cancelling a provider owned by its cached model.
        using var detached = new CancellationTokenSource();
        void OnDetached(object? sender, VisualTreeAttachmentEventArgs args) => detached.Cancel();
        _view.DetachedFromVisualTree += OnDetached;
        foreach (var viewer in waiting.Keys) viewer.PropertyChanged += OnScrolled;
        try { await activation.WaitAsync(detached.Token); }
        catch (OperationCanceledException) { return; }
        finally
        {
            _view.DetachedFromVisualTree -= OnDetached;
            foreach (var viewer in waiting.Keys) viewer.PropertyChanged -= OnScrolled;
        }
        if (TopLevel.GetTopLevel(_view) is null) return;
        _view.UpdateLayout();
        Apply(afterLoad: true);
    }

    private void OnLayoutUpdated(object? sender, EventArgs args)
    {
        _view.LayoutUpdated -= OnLayoutUpdated;
        Apply();
    }

    private void Apply(Dictionary<ScrollViewer, ScrollRegion>? waiting = null, bool afterLoad = false)
    {
        if (!Equals(_savedScope, Scope)) return;
        var tab = _tabs?.SelectedIndex ?? -1;
        foreach (var (name, viewer) in Regions(_view))
        {
            var region = new ScrollRegion(tab, name);
            if (!viewer.IsEffectivelyVisible || !_pending.TryGetValue(region, out var offset)) continue;
            if (waiting is not null && (viewer.Content is null || viewer.ScrollBarMaximum.Y < offset.Y ||
                                        viewer.ScrollBarMaximum.X < offset.X))
            {
                waiting[viewer] = region;
                continue;
            }
            _pending.Remove(region);
            if (afterLoad && viewer.Offset != default) continue;
            viewer.Offset = offset;
        }
    }

    // Stop at scroll boundaries so text editors, virtualized rows and lyrics never become page regions.
    internal static IEnumerable<(string Name, ScrollViewer Viewer)> Regions(Control root)
    {
        if (root is ScrollViewer or ListBox)
        {
            if (!root.Classes.Contains("pageScroll")) yield break;
            var viewer = root as ScrollViewer ?? root.GetVisualDescendants().OfType<ScrollViewer>()
                .FirstOrDefault(v => v.TemplatedParent == root && v.Name == "PART_ScrollViewer");
            if (viewer is not null) yield return (root.Name ?? "Main", viewer);
            yield break;
        }
        foreach (var child in root.GetVisualChildren().OfType<Control>())
            foreach (var region in Regions(child)) yield return region;
    }
}
