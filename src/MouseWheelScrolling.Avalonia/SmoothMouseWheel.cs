using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace MouseWheelScrolling;

/// <summary>Animates discrete mouse wheel input on a native Avalonia scroll viewer.</summary>
public sealed class SmoothMouseWheel : AvaloniaObject
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<SmoothMouseWheel, ScrollViewer, bool>("IsEnabled");

    private static readonly AttachedProperty<WheelScroller?> ScrollerProperty =
        AvaloniaProperty.RegisterAttached<SmoothMouseWheel, ScrollViewer, WheelScroller?>("Scroller");

    static SmoothMouseWheel()
    {
        IsEnabledProperty.Changed.AddClassHandler<ScrollViewer>((viewer, _) =>
        {
            if (GetIsEnabled(viewer))
                viewer.SetValue(ScrollerProperty, new WheelScroller(viewer));
            else
            {
                viewer.GetValue(ScrollerProperty)?.Dispose();
                viewer.ClearValue(ScrollerProperty);
            }
        });
    }

    private SmoothMouseWheel() { }

    public static bool GetIsEnabled(ScrollViewer viewer) => viewer.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(ScrollViewer viewer, bool value) => viewer.SetValue(IsEnabledProperty, value);

    private sealed class WheelScroller : IDisposable
    {
        // Device-independent pixels per wheel notch.
        private const double WheelStep = 64;
        private readonly ScrollViewer _viewer;
        private readonly Action<TimeSpan> _frameCallback;
        private ScrollAnimation? _animation;
        private bool _framePending;
        private bool _settingOffset;

        public WheelScroller(ScrollViewer viewer)
        {
            _viewer = viewer;
            _frameCallback = OnFrame;
            viewer.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
            viewer.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
            viewer.PropertyChanged += OnViewerChanged;
            viewer.DetachedFromVisualTree += OnDetached;
        }

        public void Dispose()
        {
            _animation = null;
            _viewer.RemoveHandler(InputElement.PointerWheelChangedEvent, OnWheel);
            _viewer.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressed);
            _viewer.PropertyChanged -= OnViewerChanged;
            _viewer.DetachedFromVisualTree -= OnDetached;
        }

        private void OnWheel(object? sender, PointerWheelEventArgs args)
        {
            // An outer viewer must give the innermost viewer the first chance to scroll.
            if (args.Source is not Visual source ||
                !ReferenceEquals(source.FindAncestorOfType<ScrollViewer>(includeSelf: true), _viewer) ||
                source.FindAncestorOfType<ScrollContentPresenter>(includeSelf: true) is not { } presenter ||
                !ReferenceEquals(presenter.TemplatedParent, _viewer))
                return;

            if (args.Pointer.Type != PointerType.Mouse || !IsDiscreteWheelDelta(args.Delta) ||
                args.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift) ||
                ChildUsesWheel(source, presenter, args.Delta) ||
                presenter.Child is ILogicalScrollable { IsLogicalScrollEnabled: true } ||
                presenter.HorizontalSnapPointsType != SnapPointsType.None ||
                presenter.VerticalSnapPointsType != SnapPointsType.None ||
                !_viewer.IsEffectivelyEnabled || TopLevel.GetTopLevel(_viewer) is not { } root)
            {
                _animation = null;
                return;
            }

            var delta = args.Delta;
            if (args.KeyModifiers == KeyModifiers.Shift && delta.X == 0)
                delta = new Vector(delta.Y, 0);
            else if (presenter.FlowDirection == FlowDirection.RightToLeft)
                delta = new Vector(-delta.X, delta.Y);

            var step = new Vector(presenter.CanHorizontallyScroll ? -delta.X * WheelStep : 0,
                presenter.CanVerticallyScroll ? -delta.Y * WheelStep : 0);
            if (step == default) return;

            var current = _viewer.Offset;
            var pendingTarget = Clamp(_animation?.Target ?? current);
            var basis = new Vector(
                RetargetAxis(current.X, pendingTarget.X, step.X),
                RetargetAxis(current.Y, pendingTarget.Y, step.Y));
            var target = Clamp(basis + step);
            if (target == pendingTarget)
            {
                // Let Avalonia chain overscroll after reaching the edge. While the animation
                // is still approaching it, another notch must not jump to the edge.
                args.Handled = _animation is not null && pendingTarget != current;
                return;
            }

            if (target == current)
            {
                _animation = null;
                args.Handled = true;
                return;
            }

            var now = Stopwatch.GetTimestamp();
            var velocity = _animation?.GetVelocity(now) ?? default;
            _animation = ScrollAnimation.Start(current, target, velocity, now);
            args.Handled = true;
            RequestFrame(root);
        }

        private void OnFrame(TimeSpan _)
        {
            _framePending = false;
            if (_animation is not { } animation) return;
            if (!_viewer.IsEffectivelyVisible || !_viewer.IsEffectivelyEnabled ||
                TopLevel.GetTopLevel(_viewer) is not { } root)
            {
                _animation = null;
                return;
            }

            var target = Clamp(animation.Target);
            var offset = Clamp(animation.GetOffset(Stopwatch.GetTimestamp()));
            var remaining = target - offset;
            var finish = Math.Max(Math.Abs(remaining.X), Math.Abs(remaining.Y)) * root.RenderScaling <= 0.5;
            if (finish) _animation = null;

            _settingOffset = true;
            try
            {
                _viewer.SetCurrentValue(ScrollViewer.OffsetProperty, finish ? target : offset);
            }
            finally
            {
                _settingOffset = false;
            }

            if (_animation is not null) RequestFrame(root);
        }

        private void RequestFrame(TopLevel root)
        {
            if (_framePending) return;
            _framePending = true;
            root.RequestAnimationFrame(_frameCallback);
        }

        private void OnPointerPressed(object? sender, PointerPressedEventArgs args) => _animation = null;

        private void OnDetached(object? sender, VisualTreeAttachmentEventArgs args) => _animation = null;

        private void OnViewerChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            // Keyboard, direct manipulation and application-initiated scrolling take over.
            if (args.Property == ScrollViewer.OffsetProperty && !_settingOffset)
                _animation = null;
        }

        private Vector Clamp(Vector offset)
        {
            var maximum = _viewer.ScrollBarMaximum;
            return new Vector(Math.Clamp(offset.X, 0, maximum.X), Math.Clamp(offset.Y, 0, maximum.Y));
        }

        private static bool ChildUsesWheel(Visual source, ScrollContentPresenter presenter, Vector delta)
        {
            // Keep native wheel selection and value changes when the viewer contains a form.
            return source.GetSelfAndVisualAncestors().TakeWhile(visual => visual != presenter).Any(visual =>
                (visual is ComboBox { IsEffectivelyEnabled: true } comboBox &&
                 (comboBox.IsFocused || comboBox.IsDropDownOpen)) ||
                (delta.Y != 0 && visual is ButtonSpinner
                    { IsEffectivelyEnabled: true, AllowSpin: true, IsKeyboardFocusWithin: true }));
        }

        // Avalonia can report precise scrolling as mouse input. Fractional deltas retain their
        // native path. A driver that reports integral touchpad deltas can still match this filter.
        private static bool IsDiscreteWheelDelta(Vector delta) =>
            delta != default && IsWholeNotch(delta.X) && IsWholeNotch(delta.Y);

        private static bool IsWholeNotch(double value) =>
            value == 0 || Math.Abs(value) >= 0.999 && Math.Abs(value - Math.Round(value)) < 0.001;

        private static double RetargetAxis(double current, double target, double step) =>
            (target - current) * step < 0 ? current : target;
    }

    private readonly record struct ScrollAnimation(Vector Origin, Vector Target, Vector StartTangent,
        double Duration, long StartedAt)
    {
        public static ScrollAnimation Start(Vector origin, Vector target, Vector velocity, long now)
        {
            var delta = target - origin;
            var distance = Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y));
            // As in Chromium, large bursts finish sooner than small steps.
            var duration = Math.Clamp(0.19 - distance * 0.00025, 0.10, 0.18);
            return new ScrollAnimation(origin, target, new Vector(
                LimitTangent(velocity.X * duration, delta.X),
                LimitTangent(velocity.Y * duration, delta.Y)), duration, now);
        }

        public Vector GetOffset(long now)
        {
            var t = Progress(now);
            if (t >= 1) return Target;

            // Cubic Hermite interpolation shares the previous velocity where it will not
            // overshoot. The target has zero velocity.
            var remaining = 1 - t;
            return Origin + (Target - Origin) * (t * t * (3 - 2 * t)) +
                   StartTangent * (t * remaining * remaining);
        }

        public Vector GetVelocity(long now)
        {
            var t = Progress(now);
            return ((Target - Origin) * (6 * t * (1 - t)) +
                    StartTangent * ((1 - t) * (1 - 3 * t))) / Duration;
        }

        private double Progress(long now) => Math.Min(1, Stopwatch.GetElapsedTime(StartedAt, now).TotalSeconds / Duration);

        private static double LimitTangent(double tangent, double delta) =>
            Math.Clamp(tangent, Math.Min(0, 3 * delta), Math.Max(0, 3 * delta));
    }
}
