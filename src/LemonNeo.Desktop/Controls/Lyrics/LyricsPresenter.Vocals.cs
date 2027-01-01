using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LemonNeo.Core.Lyrics;

namespace LemonNeo.Desktop.Controls.Lyrics;

public sealed partial class LyricsPresenter
{
    private sealed record BackgroundControls(LyricsLine Source, VocalPanel Panel, LyricText Text, LyricText? Translation);
    private readonly record struct Voice(int Row, int Start, int End, bool Background)
    {
        public double LayoutStart => Background ? Start - VocalPanel.SpaceMs : Start;
    }

    // Measure the words at their normal size throughout the reveal. Only the space
    // occupied by the group changes, so wrapping and the sweep stay stable.
    private sealed class VocalPanel : StackPanel
    {
        public const double SpaceMs = 320;
        private const double FadeOutMs = 240;
        public const double ExitMs = FadeOutMs + SpaceMs;
        private double _space = 1;

        private static double SmoothStep(double fraction)
        {
            var t = Math.Clamp(fraction, 0, 1);
            return t * t * (3 - 2 * t);
        }

        public void Reveal(double position, Voice voice, bool reduceMotion)
        {
            // Move neighbouring rows only while the vocal and its translation are transparent.
            var space = reduceMotion ? 1 : position < voice.Start
                ? SmoothStep((position - voice.LayoutStart) / SpaceMs)
                : 1 - SmoothStep((position - voice.End - FadeOutMs) / SpaceMs);
            var fadeInMs = Math.Min(220, (voice.End - (double)voice.Start) / 2);
            var opacity = reduceMotion ? 1 : position < voice.End
                ? SmoothStep((position - voice.Start) / fadeInMs)
                : 1 - SmoothStep((position - voice.End) / FadeOutMs);
            IsVisible = true;
            if (_space != space)
            {
                _space = space;
                InvalidateMeasure();
            }
            if (Opacity == opacity) return;
            Opacity = opacity;
            IsHitTestVisible = IsEnabled = opacity > 0;
            Effect = opacity is > 0 and < 1 ? new ImmutableBlurEffect(6 * (1 - opacity)) : null;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var size = base.MeasureOverride(availableSize);
            return Orientation == Orientation.Horizontal
                ? size.WithWidth(size.Width * _space)
                : size.WithHeight(size.Height * _space);
        }
    }

    private readonly List<Voice> _voices = [];
    private readonly List<Voice> _activeVoices = [];
    private int _nextVoice;
    private double _lastVoicePosition;

    private TextAlignment VocalAlignment(LyricsLineAlignment side, TextAlignment fallback) =>
        TextAlignment != TextAlignment.Left || UsesVerticalLayout ? fallback : side switch
        {
            LyricsLineAlignment.Left => TextAlignment.Left,
            LyricsLineAlignment.Right => TextAlignment.Right,
            _ => fallback
        };

    private BackgroundControls? AddBackground(LyricsLine main, StackPanel panel, Func<TextBlock, Control> wrap)
    {
        var source = main.BackgroundLine;
        if (source is null && !string.IsNullOrWhiteSpace(main.BackgroundText))
            source = new LyricsLine(main.BackgroundText);
        if (source is null || string.IsNullOrWhiteSpace(source.Text) && source.Words is not { Count: > 0 }) return null;

        var text = new LyricText
        {
            Text = source.Text, Words = source.Words, Background = Brushes.Transparent,
            LineStartTimeMs = source.EffectiveStartTimeMs ?? main.EffectiveStartTimeMs,
            LineEndTimeMs = source.EffectiveEndTimeMs ?? main.EffectiveEndTimeMs,
            TextWrapping = IsCompact ? TextWrapping.NoWrap : TextWrapping.Wrap, IsVertical = UsesVerticalLayout
        };
        var group = new VocalPanel
        {
            IsVisible = text.LineStartTimeMs is null, Orientation = panel.Orientation,
            ClipToBounds = true
        };
        group.Children.Add(wrap(text));
        var translated = source.Translations?.GetValueOrDefault("zh") ?? source.Translations?.Values.FirstOrDefault();
        LyricText? translation = null;
        if (!string.IsNullOrWhiteSpace(translated))
        {
            translation = new LyricText { Text = translated, TextWrapping = text.TextWrapping, IsVertical = UsesVerticalLayout };
            group.Children.Add(wrap(translation));
        }

        panel.Children.Add(group);
        return new BackgroundControls(source, group, text, translation);
    }

    private void StyleBackground(BackgroundControls background, LyricText main)
    {
        var text = background.Text;
        text.TextAlignment = VocalAlignment(background.Source.Alignment, main.TextAlignment);
        text.FontFamily = main.FontFamily;
        text.FontSize = FontSize * .78;
        text.FontWeight = BoldLyrics ? FontWeight.SemiBold : FontWeight.Normal;
        text.Foreground = UnreachedBrush ?? Foreground;
        text.ReachedBrush = ReachedBrush;
        text.ReduceMotion = ReduceMotion;
        text.LongWordDurationMultiplier = LongWordDurationMultiplier;
        text.Opacity = .86;
        if (background.Translation is not { } translation) return;
        translation.FontFamily = text.FontFamily;
        translation.FontSize = FontSize * .65;
        translation.Foreground = Foreground;
        translation.Opacity = SubTextOpacity;
        translation.TextAlignment = text.TextAlignment;
        translation.IsVisible = ShowTranslation;
        if (translation.Parent is LyricLineViewport viewport) viewport.IsVisible = ShowTranslation;
    }

    // Keep a single scroll anchor. Other voices have independent intervals and can keep
    // singing across the next lead's start, or enter before their own lead.
    private void BuildVocalTimeline()
    {
        _voices.Clear();
        _activeVoices.Clear();
        _nextVoice = 0;
        // The compact presenter only highlights the lead in the current desktop block.
        var overlap = !IsCompact && _rows.Any(row => row.Source.Main.Alignment == LyricsLineAlignment.Right ||
                                                   row.Background?.Source.Alignment == LyricsLineAlignment.Right);
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            if (row.Background?.Text is { LineStartTimeMs: { } start } text)
            {
                var end = text.LineEndTimeMs ?? row.NextStartTimeMs ?? int.MaxValue;
                if (end > start) _voices.Add(new(i, start, end, true));
            }
            if (overlap && row.NextStartTimeMs is { } next &&
                row.Main.LineEndTimeMs is { } finish && finish > next)
                _voices.Add(new(i, next, finish, false));
        }
        _voices.Sort((a, b) => a.LayoutStart.CompareTo(b.LayoutStart));
    }

    // If the backing vocal closes a desktop block, fade the block once at a stable size.
    private bool FadesWithBlock(Voice voice) =>
        IsCompact && voice.Row == CurrentIndex && voice.End == _rows[voice.Row].VocalEndTimeMs;

    private bool VoiceEnded(Voice voice, double position)
    {
        if (!voice.Background || ReduceMotion) return position >= voice.End;
        return position >= voice.End + (FadesWithBlock(voice) ? LyricLineTransition.FadeOutMs : VocalPanel.ExitMs);
    }

    private void UpdateVocals(double position, bool enabled)
    {
        if (_voices.Count == 0) return;
        // Rewind on seeks. During normal playback only visit newly started and active voices.
        var rewind = position < _lastVoicePosition;
        _lastVoicePosition = position;
        if (rewind || !enabled) _nextVoice = 0;
        for (var i = _activeVoices.Count - 1; i >= 0; i--)
        {
            var voice = _activeVoices[i];
            if (enabled && !rewind && !VoiceEnded(voice, position)) continue;
            _activeVoices.RemoveAt(i);
            var row = _rows[voice.Row];
            if (voice.Background)
            {
                row.Background!.Panel.IsVisible = false;
                row.Background.Text.IsHighlighted = false;
                if (row.Background.Text.Parent is LyricLineViewport viewport) viewport.IsActive = false;
                if (row.Background.Translation?.Parent is LyricLineViewport translation) translation.IsActive = false;
            }
            else row.Main.IsHighlighted = row.Romanization.IsHighlighted = false;
            if (voice.Row == CurrentIndex) continue;
            row.Panel.Opacity = .62;
            if (_focusedIndex >= 0) row.Panel.Effect = _inactiveBlur;
        }
        if (!enabled) return;
        while (_nextVoice < _voices.Count && _voices[_nextVoice].LayoutStart <= position)
        {
            var voice = _voices[_nextVoice++];
            if (!VoiceEnded(voice, position)) _activeVoices.Add(voice);
        }
        foreach (var voice in _activeVoices)
        {
            var row = _rows[voice.Row];
            // The desktop preview must not expand or light up before the block switches.
            if (IsCompact && voice.Row != CurrentIndex) continue;
            if (voice.Background)
            {
                if (ReduceMotion && position < voice.Start) continue;
                var background = row.Background!;
                background.Panel.Reveal(FadesWithBlock(voice) ? Math.Min(position, voice.End) : position, voice, ReduceMotion);
                background.Text.PositionMilliseconds = position;
                background.Text.IsHighlighted = background.Panel.Opacity > 0;
                UpdateLinePosition(background.Text, background.Source, row, position);
                if (background.Translation is { } translation)
                    UpdateLinePosition(translation, background.Source, row, position);
                if (!background.Text.IsHighlighted)
                {
                    if (voice.Row != CurrentIndex && !row.Main.IsHighlighted)
                    {
                        row.Panel.Opacity = .62;
                        if (_focusedIndex >= 0) row.Panel.Effect = _inactiveBlur;
                    }
                    continue;
                }
            }
            else
            {
                row.Main.PositionMilliseconds = row.Romanization.PositionMilliseconds = position;
                row.Main.IsHighlighted = true;
                UpdateAuxiliary(row, position);
                UpdateLinePosition(row.Main, row.Source.Main, row, position);
            }
            row.Panel.Effect = null;
            row.Panel.Opacity = 1;
        }
    }
}
