using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using LemonNeo.Core.Playback;

namespace LemonNeo.Desktop.Controls.Playback;

public sealed class EqualizerCurveEditor : TemplatedControl
{
    private const double RangeDb = 19;
    public static Thickness PlotMargin { get; } = new(42, 14, 23, 27);
    public static readonly StyledProperty<ImmutableArray<double>> GainsProperty =
        AvaloniaProperty.Register<EqualizerCurveEditor, ImmutableArray<double>>(nameof(Gains), DecodeProfile.Flat,
            coerce: (_, gains) => !gains.IsDefault && gains.Length == DecodeProfile.BandFrequencies.Length ? gains : DecodeProfile.Flat);
    public static readonly StyledProperty<ImmutableArray<EqBand>> BandsProperty =
        AvaloniaProperty.Register<EqualizerCurveEditor, ImmutableArray<EqBand>>(nameof(Bands), []);
    public ImmutableArray<EqBand> Bands { get => GetValue(BandsProperty); set => SetValue(BandsProperty, value); }
    public static readonly StyledProperty<HeadphoneCorrection?> CorrectionProperty =
        AvaloniaProperty.Register<EqualizerCurveEditor, HeadphoneCorrection?>(nameof(Correction));
    public HeadphoneCorrection? Correction { get => GetValue(CorrectionProperty); set => SetValue(CorrectionProperty, value); }
    private bool Parametric => !Bands.IsDefaultOrEmpty;
    private int Count => Parametric ? Bands.Length : Gains.Length;
    private double Frequency(int i) => Parametric ? Bands[i].Frequency : DecodeProfile.BandFrequencies[i];
    private double Gain(int i) => Parametric ? Bands[i].Gain : Gains[i];

    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<EqualizerCurveEditor, int>(nameof(SelectedIndex));
    public static readonly StyledProperty<int> SampleRateProperty =
        AvaloniaProperty.Register<EqualizerCurveEditor, int>(nameof(SampleRate), EqualizerResponse.ReferenceSampleRate,
            coerce: (_, rate) => rate > 0 ? rate : EqualizerResponse.ReferenceSampleRate);
    public static readonly StyledProperty<IBrush?> PointFillProperty =
        AvaloniaProperty.Register<EqualizerCurveEditor, IBrush?>(nameof(PointFill));
    public IBrush? PointFill { get => GetValue(PointFillProperty); set => SetValue(PointFillProperty, value); }
    public static readonly StyledProperty<IBrush?> CurveBrushProperty =
        AvaloniaProperty.Register<EqualizerCurveEditor, IBrush?>(nameof(CurveBrush));

    public ImmutableArray<double> Gains { get => GetValue(GainsProperty); set => SetValue(GainsProperty, value); }
    public int SelectedIndex { get => GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }
    public int SampleRate { get => GetValue(SampleRateProperty); set => SetValue(SampleRateProperty, value); }
    public IBrush? CurveBrush { get => GetValue(CurveBrushProperty); set => SetValue(CurveBrushProperty, value); }

    private EqualizerResponse _response = new(DecodeProfile.Flat, EqualizerResponse.ReferenceSampleRate);
    private IPointer? _dragPointer;
    private double _pressX, _pressY, _pressGain, _pressHz;
    private EqualizerResponse? _corrected;
    private int _dragBand;

    static EqualizerCurveEditor()
    {
        AffectsRender<EqualizerCurveEditor>(GainsProperty, BandsProperty, CorrectionProperty, SelectedIndexProperty, SampleRateProperty, CurveBrushProperty,
            ForegroundProperty, BackgroundProperty, PointFillProperty, BorderBrushProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GainsProperty || change.Property == SampleRateProperty ||
            change.Property == BandsProperty || change.Property == CorrectionProperty)
        {
            var profile = new DecodeProfile { Gains = Gains, Bands = Bands, Parametric = Parametric };
            _response = new EqualizerResponse(profile, SampleRate);
            _corrected = Correction is { Enabled: true, Strength: > 0 }
                ? new EqualizerResponse(profile with { Correction = Correction }, SampleRate) : null;
        }
    }

    private Rect Plot => new Rect(Bounds.Size).Deflate(PlotMargin);
    private static double X(Rect plot, double hz) => plot.X + plot.Width * FrequencyAxis.Position(hz);
    private static double Y(Rect plot, double db) => plot.Center.Y - Math.Clamp(db, -RangeDb, RangeDb) * plot.Height / (2 * RangeDb);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var plot = Plot;
        if (plot.Width < 1 || plot.Height < 1 || Foreground is null || CurveBrush is null) return;
        context.DrawRectangle(Background, null, new Rect(Bounds.Size), 8, 8);
        var grid = new Pen(BorderBrush, 1);
        for (var db = -12; db <= 12; db += 6)
        {
            var y = Y(plot, db);
            context.DrawLine(db == 0 ? new Pen(Foreground, 1) : grid, new Point(plot.X, y), new Point(plot.Right, y));
            var label = Label(db == 0 ? "0 dB" : db.ToString("+0;-0", CultureInfo.CurrentCulture));
            context.DrawText(label, new Point(plot.X - label.Width - 7, y - label.Height / 2));
        }

        for (var i = 0; i < DecodeProfile.BandFrequencies.Length; i++)
        {
            var hz = DecodeProfile.BandFrequencies[i];
            var label = hz >= 1000 ? $"{hz / 1000d:0.#}k" : hz.ToString();
            DrawTick(context, plot, hz, plot.Width >= 530 || i % 2 == 0 ? label : null, grid);
        }

        var end = Math.Min(FrequencyAxis.HighHz, SampleRate / 2d);
        if (end > FrequencyAxis.LowHz)
        {
            if (_corrected != null) DrawResponse(_corrected, new Pen(Foreground, 1.5, DashStyle.Dash));
            DrawResponse(_response, new Pen(CurveBrush, 2.5));
        }

        void DrawResponse(EqualizerResponse response, Pen pen)
        {
            var line = new StreamGeometry();
            var width = X(plot, end) - plot.X;
            var steps = Math.Max(1, (int)Math.Ceiling(width / 2));
            using (var path = line.Open())
            {
                path.BeginFigure(new Point(plot.X, Y(plot, response.GainAt(FrequencyAxis.LowHz))), false);
                for (var i = 1; i <= steps; i++)
                {
                    var x = plot.X + width * i / steps;
                    var hz = FrequencyAxis.Hertz((x - plot.X) / plot.Width);
                    path.LineTo(new Point(x, Y(plot, response.GainAt(hz))));
                }
                path.EndFigure(false);
            }
            context.DrawGeometry(null, pen, line);
        }

        for (var i = 0; i < Count; i++)
        {
            var hz = Frequency(i);
            var audible = hz < SampleRate / 2d;
            var point = new Point(X(plot, hz), Y(plot, audible ? _response.GainAt(hz) : Gain(i)));
            var ink = audible ? CurveBrush : Foreground;
            context.DrawEllipse(i == SelectedIndex ? ink : PointFill, new Pen(ink, 2), point, 4.5, 4.5);
            if (i == SelectedIndex) context.DrawEllipse(null, new Pen(ink, 1), point, 8, 8);
        }
    }

    private FormattedText Label(string value) => new(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(FontFamily), 11, Foreground);

    private void DrawTick(DrawingContext context, Rect plot, double hz, string? text, Pen grid)
    {
        var x = X(plot, hz);
        context.DrawLine(grid, new Point(x, plot.Y), new Point(x, plot.Bottom));
        if (text is null) return;
        var label = Label(text);
        context.DrawText(label, new Point(x - label.Width / 2, plot.Bottom + 4));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetPosition(this);
        var plot = Plot;
        if (_dragPointer is not null || !plot.Contains(point) || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragBand = Enumerable.Range(0, Count).MinBy(i => Math.Abs(X(plot, Frequency(i)) - point.X));
        SetCurrentValue(SelectedIndexProperty, _dragBand);
        _pressGain = Gain(_dragBand);
        _pressHz = Frequency(_dragBand);
        _pressX = point.X;
        _pressY = e.GetPosition(TopLevel.GetTopLevel(this)).Y;
        _dragPointer = e.Pointer;
        e.Pointer.Capture(this);
        Focus();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer != _dragPointer || Plot.Height <= 0) return;
        if (_dragBand >= Count || Plot.Width <= 0) return;
        var scale = Parametric && Bands[_dragBand].Filter != EqFilter.Peak ? 2 : 1;
        var gain = _pressGain + (_pressY - e.GetPosition(TopLevel.GetTopLevel(this)).Y) * 2 * RangeDb / Plot.Height * scale;
        var dx = e.GetPosition(this).X - _pressX;
        var hz = FrequencyAxis.Hertz(FrequencyAxis.Position(_pressHz) + dx / Plot.Width);
        SetGain(_dragBand, gain, Math.Abs(dx) < 2 ? _pressHz : Math.Round(hz));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != _dragPointer) return;
        e.Pointer.Capture(null);
        _dragPointer = null;
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_dragPointer == e.Pointer) _dragPointer = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if ((uint)SelectedIndex >= Count) return;
        switch (e.Key)
        {
            case Key.Left:
            case Key.Right:
                SetCurrentValue(SelectedIndexProperty, Math.Clamp(SelectedIndex + (e.Key == Key.Left ? -1 : 1), 0, Count - 1));
                break;
            case Key.Up:
            case Key.Down:
                SetGain(SelectedIndex, Gain(SelectedIndex) + (e.Key == Key.Up ? 0.5 : -0.5));
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void SetGain(int index, double value, double? frequency = null)
    {
        var gain = Math.Clamp(Math.Round(value * 2) / 2, -12, 12);
        if (Parametric)
        {
            var band = Bands[index] with { Gain = gain, Frequency = Math.Clamp(frequency ?? Frequency(index), 20, 20000) };
            if (band != Bands[index]) SetCurrentValue(BandsProperty, Bands.SetItem(index, band));
        }
        else if (gain != Gains[index]) SetCurrentValue(GainsProperty, Gains.SetItem(index, gain));
    }
}
