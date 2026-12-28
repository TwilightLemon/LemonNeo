namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes;

/// <summary>
/// All clockwork motion for one frame, derived as pure functions of playback time, the current line and the
/// audio envelope. Nothing is integrated across frames, so seeking, pausing and the reduce-motion still frame
/// stay consistent and the paint pass never mutates the cached art.
/// </summary>
internal readonly record struct PendoloMotion(
    float Time,
    float Spring,
    float WheelShift,
    float Escapement,
    float BalancePhase,
    float BalanceAngle,
    float HairRotation,
    float SecondAngle,
    float TransAngle,
    float MinuteAngle,
    float HourAngle,
    float TickRotation,
    float OuterRotation,
    float DriftX,
    float DriftY,
    float TextDriftX,
    float TextDriftY,
    float ShakeX,
    float ShakeY)
{
    public const float LineStepRadians = 0.34f;
    public const float TransTeeth = 24f;
    public const float SecondTeeth = 15f;

    public static PendoloMotion Resolve(in FoliaFrame frame, in PendoloBeat beat, float radius)
    {
        var index = frame.Index;
        var t = (float)frame.Time;
        if (frame.ReduceMotion)
        {
            // Settled, legible still: fixed gear positions, no drift, no shake, no beat jolt.
            var esc = 0.55f + index * 0.27f;
            return new PendoloMotion(t, 0f, 0f, esc, 0.7f + index * 0.4f, 0.24f + index * 0.15f, 0.32f,
                (2.10f + index * 0.22f) % FoliaMath.Tau, -esc * 1.35f,
                -MathF.PI * 0.5f + 0.62f + index * 0.31f, -MathF.PI * 0.5f + 0.34f, 0.12f + index * 0.05f,
                -0.06f, 0f, 0f, 0f, 0f, 0f, 0f);
        }

        var elapsed = MathF.Max(0f, (float)(frame.ElapsedMs / 1000d));
        var spring = PendoloBeatMath.TickSpring(elapsed);
        // The active line stays planted, so the ring only takes a partial ratchet wobble; the main wheel takes the full tick.
        var ringDrift = MathF.Sin(t * 0.21f + 0.7f) * 0.020f + MathF.Sin(t * 0.077f) * 0.009f;
        var wheelShift = LineStepRadians * spring * 0.26f + ringDrift;
        var escapement = t * 0.105f + LineStepRadians * spring * 0.85f;
        var balancePhase = t * (2.45f + beat.Bass * 2.5f);
        var balanceAngle = balancePhase * 0.11f;
        var hair = MathF.Sin(balancePhase * 1.4f) * (0.20f + 0.34f * beat.Energy) + 0.30f * spring;

        var joltGain = beat.Signal
            ? FoliaMath.Clamp01(0.35f + 0.65f * MathF.Max(beat.Beat, beat.Pulse * 0.8f))
            : FoliaMath.Clamp01(beat.Word * 1.1f);
        var jolt = PendoloBeatMath.JoltPulse(beat.BeatAge) * joltGain;
        var secondTooth = FoliaMath.Tau / SecondTeeth;
        var transTooth = FoliaMath.Tau / TransTeeth;
        var wholeSeconds = MathF.Floor(t);
        var fraction = t - wholeSeconds;
        var tickStep = PendoloBeatMath.Jolt(fraction);
        var secondAngle = (wholeSeconds + tickStep) * secondTooth - secondTooth * jolt;
        var transAngle = -escapement * 1.35f + transTooth * jolt + 0.14f;

        var minute = -MathF.PI * 0.5f + 0.52f + t * 0.10f + index * 0.31f;
        var hour = -MathF.PI * 0.5f + 0.25f + t * 0.026f + index * 0.12f;
        var tickRotation = t * 0.05f + LineStepRadians * spring * 0.12f;
        var outerRotation = -t * 0.032f + LineStepRadians * spring * 0.06f;

        var driftX = MathF.Sin(t * 0.19f + 0.6f) * radius * 0.018f + MathF.Sin(t * 0.071f) * radius * 0.006f;
        var driftY = MathF.Cos(t * 0.16f) * radius * 0.012f;

        // A small deterministic tremor on strong beats (kept tiny so text stays crisp).
        var shakeAmp = radius * 0.011f * MathF.Min(1f, beat.Beat * 1.1f + beat.Pulse * 0.15f);
        var shakeX = 0f;
        var shakeY = 0f;
        if (shakeAmp > 0.12f)
        {
            var slot = (int)MathF.Round((float)(frame.PositionMs / 17d));
            shakeX = FoliaMath.Signed(slot, 71) * shakeAmp;
            shakeY = FoliaMath.Signed(slot, 73) * shakeAmp;
        }

        return new PendoloMotion(t, spring, wheelShift, escapement, balancePhase, balanceAngle, hair, secondAngle,
            transAngle, minute, hour, tickRotation, outerRotation, driftX, driftY, -driftX * 0.35f, -driftY * 0.35f,
            shakeX, shakeY);
    }
}

internal static class PendoloBeatMath
{
    public const float WaveSeconds = 0.62f;

    /// <summary>Escapement ratchet: starts one step behind, settles with a small overshoot.</summary>
    public static float TickSpring(float elapsedSeconds)
    {
        var e = MathF.Max(0f, elapsedSeconds);
        return -MathF.Exp(-7f * e) * (MathF.Cos(13f * e) + 0.22f * MathF.Sin(13f * e));
    }

    /// <summary>Under-damped step response: 0 at age 0, 1 with a light overshoot that settles in ~0.4 s.</summary>
    public static float Jolt(float ageSeconds)
    {
        var a = MathF.Max(0f, ageSeconds);
        if (a > 0.9f) return 1f;
        return 1f - MathF.Exp(-8f * a) * (MathF.Cos(16f * a) + 0.5f * MathF.Sin(16f * a));
    }

    /// <summary>A beat's gear jolt: steps a tooth, overshoots slightly, then eases back to the resting position.</summary>
    public static float JoltPulse(float ageSeconds)
    {
        var a = MathF.Max(0f, ageSeconds);
        if (a > 1.2f) return 0f;
        return Jolt(a) * MathF.Exp(-MathF.Max(0f, a - 0.16f) * 5.2f);
    }
}
