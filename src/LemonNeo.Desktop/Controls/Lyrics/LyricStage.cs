using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using LemonNeo.Core.Lyrics;
using LemonNeo.Desktop.Abstractions.Lyrics;

namespace LemonNeo.Desktop.Controls.Lyrics;

/// <summary>Owns one renderer for the current effect and document. The presenter owns the only playback clock.</summary>
internal sealed class LyricStage : Control
{
    private readonly List<(Rect Area, int Index)> _targets = [];
    private ILyricEffectRenderer? _renderer;
    private IReadOnlyList<LyricsLine> _lines = [];
    private LyricsPresenter? _owner;
    private LyricText? _main;
    private int _index = -1;
    private double _position;
    private string? _romanization;
    private string? _translation;
    private bool _failed;

    internal event EventHandler? Failed;

    internal int HitLine(Point position)
    {
        for (var i = _targets.Count - 1; i >= 0; i--)
            if (_targets[i].Area.Contains(position)) return _targets[i].Index;
        return -1;
    }

    internal void Attach(LyricsPresenter owner, IReadOnlyList<LyricsLine> lines)
    {
        _owner = owner;
        _lines = lines;
        _failed = false;
    }

    internal void Reset()
    {
        try { _renderer?.Dispose(); }
        catch (Exception error) { Trace.TraceWarning("Could not release lyric renderer: {0}", error); }
        _renderer = null;
        _owner = null;
        _lines = [];
        _main = null;
        _index = -1;
        _targets.Clear();
        _translation = _romanization = null;
        AutomationProperties.SetName(this, null);
    }

    internal void Present(int index, LyricText main, double position, string? romanization, string? translation)
    {
        if (_owner is null || _failed) return;
        var changed = index != _index || _translation != translation || _romanization != romanization;
        if (changed)
        {
            _targets.Clear();
            AutomationProperties.SetName(this, main.Text);
        }

        _main = main;
        _index = index;
        _position = position;
        _romanization = romanization;
        _translation = translation;
        if (changed || (!_owner.ReduceMotion && _owner.Animation is { IsStatic: false }))
            InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_owner is not { Animation: { } effect } owner || _main is not { } main || _failed ||
            Bounds.Width < 8 || Bounds.Height < 8 || _index < 0) return;
        _targets.Clear();
        var frame = new LyricEffectFrame(_lines, _index, _position, main.LineStartTimeMs, main.LineEndTimeMs,
            main.LineProgress, _romanization, _translation, main.RomanizedIntervals, main.LongWordDurationMultiplier,
            Bounds.Size, new Typeface(main.FontFamily, main.FontStyle, main.FontWeight), main.FontSize,
            main.TextAlignment, owner.IsImmersive, owner.ReduceMotion, owner.DarkLyrics, owner.MeshEnabled,
            owner.ReadingTint, owner.Artwork?.Bitmap, owner.InkColor, owner.AccentColor, owner.CanvasColor,
            owner.Artwork?.EncodedData ?? default);
        try
        {
            _renderer ??= effect.CreateRenderer();
            using var clip = context.PushClip(new Rect(Bounds.Size));
            // Keep the entire surface available for browsing, including the gaps between phrases.
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            _renderer.Render(context, frame, owner.Spectrum is { } source ? source.CurrentSpectrum : [], _targets);
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Lyric effect {0} failed: {1}", effect.Name, error);
            _targets.Clear();
            _failed = true;
            Failed?.Invoke(this, EventArgs.Empty);
        }
    }
}
