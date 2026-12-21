using Avalonia;
using Avalonia.Media;
using LemonNeo.Plugin.LyricEffects.Folia.Scenes.Lumiere;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>
/// 绘光 / Lumiere. A stage-light lyric PV: volumetric beams sweep through drifting smoke while a huge Mincho lyric wakes
/// glyph by glyph, the sung syllable turning warm gold in a layered bloom. Geometric line-art diagrams, a constellation
/// cluster, floating dust and a viewfinder frame sit around the lyric; each line brings its own light rig and camera
/// push, and bass / beat / word onsets drive beam pulse, glare, dust and the tracking pool. ReduceMotion renders a
/// settled, fully legible frame with the same staged composition.
/// </summary>
internal sealed class LumiereScene : IFoliaScene
{
    private LumiereArt? _art;
    private LayoutKey _key;

    public FoliaArt Prepare(in FoliaFrame frame, List<(Rect Area, int Index)> targets)
    {
        var key = new LayoutKey(frame.Index, frame.Text, frame.Typeface.FontFamily.Name, (int)frame.Typeface.Weight,
            frame.Typeface.Style, (int)MathF.Round(frame.W), (int)MathF.Round(frame.H), frame.Immersive, frame.Light,
            frame.Seed, frame.Translation, frame.Romanization);
        if (_art is null || key != _key)
        {
            _art = new LumiereArt(in frame);
            _key = key;
        }

        _art.RegisterTargets(targets);
        return _art;
    }

    public void Dispose()
    {
        _art?.Dispose();
        _art = null;
    }

    private readonly record struct LayoutKey(int Index, string Text, string Font, int Weight, FontStyle Style, int Width,
        int Height, bool Immersive, bool Light, int Seed, string? Translation, string? Romanization);
}
