using Avalonia;
using LemonNeo.Plugin.LyricEffects.Folia;
using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Lumiere;

/// <summary>
/// Immutable paint work for one lyric line of 绘光 / Lumiere: owns the fitted typography and the seeded stage, and
/// composes the layers in stage order under a slow hand-held camera. Painting never mutates the art.
/// </summary>
internal sealed class LumiereArt : FoliaArt
{
    private readonly LumiereType _type;
    private readonly LumiereStage _stage;
    private readonly int _index;

    public LumiereArt(in FoliaFrame frame)
    {
        _index = frame.Index;
        _type = new LumiereType(in frame);
        _stage = new LumiereStage(in frame, _type.KeepOut);
    }

    public void RegisterTargets(List<(Rect Area, int Index)> targets)
    {
        targets.Add((_type.Hit, _index));
    }

    public override void Paint(SKCanvas canvas, in FoliaFrame frame)
    {
        var reduce = frame.ReduceMotion;
        var time = reduce ? 0f : (float)frame.Time;
        var elapsed = (float)frame.ElapsedMs;
        var audio = frame.Audio;
        var signal = audio.HasSignal;
        var bass = signal ? audio.Bass : 0f;
        var beat = signal ? audio.Beat : 0f;
        var treble = signal ? audio.Treble : 0f;
        var word = audio.WordPulse;
        var energy = FoliaMath.Clamp01(bass * .55f + beat * .45f + word * .55f + (signal ? audio.Pulse * .25f : 0f));

        var enter = reduce ? 1f : FoliaMath.EaseOutCubic(FoliaMath.Clamp01((elapsed + 280f) / 880f));
        var exit = reduce ? frame.Exit * .75f : frame.Exit;

        _stage.PaintBase(canvas, frame, time, energy, exit);

        if (!reduce)
        {
            var progress = FoliaMath.EaseInOutQuad(FoliaMath.Clamp01(frame.Progress));
            var push = 1.024f + .020f * progress + .006f * MathF.Sin(time * .31f + .7f) + bass * .010f;
            var driftX = (progress - .5f) * .020f +
                         (MathF.Sin(time * .21f + .4f) * .6f + MathF.Sin(time * .53f + 1.9f) * .4f) * .0042f;
            var driftY = (progress - .5f) * -.012f +
                         (MathF.Cos(time * .17f + 1.1f) * .6f + MathF.Sin(time * .47f + .3f) * .4f) * .0032f;
            var degrees = .22f * MathF.Sin(time * .13f + 2.1f) + .08f * MathF.Sin(time * .37f + .6f);
            canvas.Save();
            canvas.Translate(frame.W * .5f + driftX * frame.W, frame.H * .5f + driftY * frame.H);
            canvas.RotateDegrees(degrees);
            canvas.Scale(push, push);
            canvas.Translate(-frame.W * .5f, -frame.H * .5f);
        }

        _stage.PaintWorld(canvas, frame, time, enter, exit, energy, bass, beat, treble);
        _type.PaintBackdrop(canvas, frame, time, enter, exit, energy);
        _type.Paint(canvas, frame, time, enter, exit, energy, beat);

        if (!reduce) canvas.Restore();

        _stage.PaintForeground(canvas, frame, time, enter, exit, energy, treble);
        _type.PaintProgress(canvas, frame, time, enter, exit, energy);
        _type.PaintAux(canvas, frame, exit);
        _stage.PaintOverlay(canvas, frame, exit);
    }

    public override void Dispose()
    {
        _type.Dispose();
        _stage.Dispose();
    }
}
