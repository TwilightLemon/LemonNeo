using Avalonia.Controls;
using Avalonia.Media;
using LemonNeo.Core.Lyrics;

namespace LemonNeo.Desktop.Controls.Lyrics;

public sealed partial class LyricsPresenter
{
    private sealed record BackgroundControls(LyricsLine Source, LyricText Text, LyricText? Translation);
    private readonly record struct Voice(int Row, int Start, int End, bool Background);

    private bool _hasAlternatingVoices;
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
        panel.Children.Add(wrap(text));
        var translated = source.Translations?.GetValueOrDefault("zh") ?? source.Translations?.Values.FirstOrDefault();
        LyricText? translation = null;
        if (!string.IsNullOrWhiteSpace(translated))
        {
            translation = new LyricText { Text = translated, TextWrapping = text.TextWrapping, IsVertical = UsesVerticalLayout };
            panel.Children.Add(wrap(translation));
        }

        return new BackgroundControls(source, text, translation);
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
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            if (row.Background?.Text is { LineStartTimeMs: { } start } text)
            {
                var end = text.LineEndTimeMs ?? row.NextStartTimeMs ?? int.MaxValue;
                if (end > start) _voices.Add(new(i, start, end, true));
            }
            if (_hasAlternatingVoices && row.NextStartTimeMs is { } next &&
                row.Main.LineEndTimeMs is { } finish && finish > next)
                _voices.Add(new(i, next, finish, false));
        }
        _voices.Sort((a, b) => a.Start.CompareTo(b.Start));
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
            if (enabled && !rewind && position < voice.End) continue;
            _activeVoices.RemoveAt(i);
            var row = _rows[voice.Row];
            if (voice.Background)
            {
                row.Background!.Text.IsHighlighted = false;
                if (row.Background.Text.Parent is LyricLineViewport viewport) viewport.IsActive = false;
                if (row.Background.Translation?.Parent is LyricLineViewport translation) translation.IsActive = false;
            }
            else row.Main.IsHighlighted = row.Romanization.IsHighlighted = false;
            if (voice.Row == CurrentIndex) continue;
            row.Panel.Opacity = .62;
            if (_focusedIndex >= 0) row.Panel.Effect = _inactiveBlur;
        }
        if (!enabled) return;
        while (_nextVoice < _voices.Count && _voices[_nextVoice].Start <= position)
        {
            var voice = _voices[_nextVoice++];
            if (position < voice.End) _activeVoices.Add(voice);
        }
        foreach (var voice in _activeVoices)
        {
            var row = _rows[voice.Row];
            row.Panel.Effect = null;
            row.Panel.Opacity = 1;
            if (voice.Background)
            {
                var background = row.Background!;
                background.Text.PositionMilliseconds = position;
                background.Text.IsHighlighted = true;
                UpdateLinePosition(background.Text, background.Source, row, position);
                if (background.Translation is { } translation)
                    UpdateLinePosition(translation, background.Source, row, position);
            }
            else
            {
                row.Main.PositionMilliseconds = row.Romanization.PositionMilliseconds = position;
                row.Main.IsHighlighted = true;
                UpdateAuxiliary(row, position);
                UpdateLinePosition(row.Main, row.Source.Main, row, position);
            }
        }
    }
}
