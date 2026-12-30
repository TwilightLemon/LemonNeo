using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.Controls.Navigation;

internal sealed class ScrollPagination(Control view, IPagedList page)
{
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private ScrollViewer? _pending;
    private object? _scope;
    private bool _loading;
    private long _readyAt;
    private long _lastWheel;

    internal static void Attach(Control view, IPagedList page)
    {
        var pager = new ScrollPagination(view, page);
        pager._settle.Tick += pager.OnSettled;
        view.AddHandler(ScrollViewer.ScrollChangedEvent, pager.OnScroll, RoutingStrategies.Bubble, true);
        view.AddHandler(InputElement.PointerWheelChangedEvent, pager.OnWheel, RoutingStrategies.Tunnel, true);
        view.AddHandler(InputElement.KeyDownEvent, pager.OnKey, RoutingStrategies.Tunnel, true);
        view.DetachedFromVisualTree += (_, _) => pager.Cancel();
    }

    private static bool IsRegion(ScrollViewer viewer) => viewer.Classes.Contains("pageScroll") ||
        viewer.TemplatedParent is ListBox list && list.Classes.Contains("pageScroll");

    private static bool AtEnd(ScrollViewer viewer) => viewer.IsEffectivelyVisible && viewer.Viewport.Height > 0 &&
        viewer.ScrollBarMaximum.Y - viewer.Offset.Y <= 1;

    private void OnScroll(object? sender, ScrollChangedEventArgs args)
    {
        if (args.Source is not ScrollViewer viewer || !IsRegion(viewer)) return;
        if (!AtEnd(viewer))
        {
            if (_pending == viewer) Cancel();
            return;
        }
        // Layout, filtering and extent changes must not recursively drain the catalog.
        if (args.OffsetDelta.Y > 0) Schedule(viewer);
    }

    private void OnWheel(object? sender, PointerWheelEventArgs args)
    {
        var now = Environment.TickCount64;
        var newGesture = now - _lastWheel > 400;
        _lastWheel = now;
        if (args.Delta.Y > 0) Cancel();
        // Short lists and failed loads can already be at the end with no offset change.
        if (args.Delta.Y < 0 && newGesture) TryCurrent(args.Source);
    }

    private void OnKey(object? sender, KeyEventArgs args)
    {
        if (args.Key is Key.End or Key.PageDown or Key.Down) TryCurrent(args.Source);
    }

    private void TryCurrent(object? source)
    {
        if (source is not Control control) return;
        var viewer = control.GetSelfAndVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
        if (viewer is null)
            viewer = PageViewport.Regions(view).Select(r => r.Viewer).FirstOrDefault(v => v.IsEffectivelyVisible);
        if (viewer is not null && IsRegion(viewer) && AtEnd(viewer)) Schedule(viewer);
    }

    private void Schedule(ScrollViewer viewer)
    {
        if (_loading || !page.CanLoadMore || !ReferenceEquals(view.DataContext, page)) return;
        _pending = viewer;
        _scope = (page as PageViewModel)?.ScrollScope;
        _settle.Stop();
        _settle.Interval = TimeSpan.FromMilliseconds(Math.Max(140, _readyAt - Environment.TickCount64));
        _settle.Start();
    }

    private void Cancel()
    {
        _settle.Stop();
        _pending = null;
    }

    private async void OnSettled(object? sender, EventArgs args)
    {
        var viewer = _pending;
        Cancel();
        if (_loading || viewer is null || !viewer.IsAttachedToVisualTree() || !AtEnd(viewer) ||
            !ReferenceEquals(view.DataContext, page) || !Equals(_scope, (page as PageViewModel)?.ScrollScope) ||
            !page.CanLoadMore) return;
        _loading = true;
        try { await page.LoadMoreAsync(); }
        finally
        {
            _readyAt = Environment.TickCount64 + 500;
            _loading = false;
        }
    }
}
