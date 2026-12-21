using Avalonia;
using Avalonia.Media;
using LemonNeo.Desktop.Abstractions.Lyrics;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>
/// 云阶 / Partita (Style.Steps). The active line is set as a staggered staircase of 2–4 serif rows: each row carries
/// its own indent, anchor tick and fine guide rule, enters on the beat of its first word and warms to gold as it is
/// sung. The current syllable lifts, grows and blooms amber while finished ones settle back to soft white, an
/// oversized ghost echo of the line drifts behind the stair, and composed geometric marks / dust / a gentle camera
/// sway breathe with the bass. Built as an original Skia interpretation of folia-major's stepped typography.
/// </summary>
internal sealed class PartitaScene : IFoliaScene
{
    private const int RetiredLimit = 6;
    private readonly List<PartitaArt> _retired = [];
    private PartitaArt? _art;
    private LayoutKey _key;

    public FoliaArt Prepare(in FoliaFrame frame, List<(Rect Area, int Index)> targets)
    {
        var key = BuildKey(in frame);
        if (_art is null || key != _key)
        {
            if (_art is not null)
            {
                _retired.Add(_art);
                while (_retired.Count > RetiredLimit)
                {
                    _retired[0].Dispose();
                    _retired.RemoveAt(0);
                }
            }

            _art = new PartitaArt(in frame);
            _key = key;
        }

        _art.RegisterTargets(targets);
        return _art;
    }

    public void Dispose()
    {
        foreach (var art in _retired) art.Dispose();
        _retired.Clear();
        _art?.Dispose();
        _art = null;
    }

    private readonly record struct LayoutKey(int Index, string Text, string Font, int Weight, FontStyle Style, int Width,
        int Height, bool Immersive, string? Translation, string? Romanization, int Seed, int TimingHash);

    private static LayoutKey BuildKey(in FoliaFrame frame)
    {
        unchecked
        {
            uint hash = 2166136261u;
            var words = frame.Source.Line.Words;
            if (words is not null)
            {
                hash = (hash ^ (uint)words.Count) * 16777619u;
                for (var i = 0; i < words.Count; i++)
                {
                    var word = words[i];
                    hash = (hash ^ (uint)word.StartTimeMs) * 16777619u;
                    hash = (hash ^ (uint)word.EndTimeMs) * 16777619u;
                    hash = (hash ^ (uint)word.Text.Length) * 16777619u;
                }
            }

            hash = (hash ^ (uint)(frame.Source.LineStartTimeMs ?? 0)) * 16777619u;
            hash = (hash ^ (uint)(frame.Source.LineEndTimeMs ?? 0)) * 16777619u;
            return new LayoutKey(frame.Index, frame.Text, frame.Typeface.FontFamily.Name, (int)frame.Typeface.Weight,
                frame.Typeface.Style, (int)MathF.Round(frame.W), (int)MathF.Round(frame.H), frame.Immersive,
                frame.Translation, frame.Romanization, frame.Seed, (int)hash);
        }
    }
}
