namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Tune;

internal enum TuneAct
{
    Fly,
    Walk,
    Look,
    Listen,
    Guitar,
    Type,
    Tea,
    Warm
}

internal enum TuneArms
{
    Down,
    Wave,
    Point,
    Up,
    Hold,
    Out,
    Type,
    Strum,
    Shade
}

internal struct TunePose
{
    public int Air;
    public int Dip;
    public int Step;
    public TuneArms Arms;
    public int Side;
    public bool LookUp;
    public bool Happy;
    public bool Mouth;
    public bool Blink;
    public bool Sip;
    public int Gaze;
    public bool Flip;
}

/// <summary>Everything one painted frame needs to know about the little traveler: where it is, what it does and how.</summary>
internal sealed class TuneStageState
{
    public int Scene;
    public float T;
    public float Local;
    public int Seed;
    public int Cols;
    public int Rows;
    public float WorldCells;
    public float Cam;
    public float View;
    public float ActorWorldX;
    public float ActorScreenX;
    public float GroundRow;
    public TuneAct Act;
    public float ActAge;
    public float ActLeft;
    public int Gait;
    public int Facing;
    public float Excite;
    public float BeatPhase;
    public int BeatIndex;
    public TunePose Pose;
    public bool Reduce;
    public bool Grounded;
}

/// <summary>
/// The traveler's script through each scene: where it walks, where it stops and what it does there, the camera that
/// follows it, its four-frame gait and the pure mood function that turns the music's beat and the sung grapheme into
/// a nod, a step, a wave, a point or a jump. Scene time is the song clock; each line starts its scene on a chosen
/// stop (variant A or B) so a short line always visits the scene's signature moment.
/// </summary>
internal static class TuneStage
{
    /// <summary>Walking speed in screen widths per second.</summary>
    public const float WalkSpeed = .09f;

    private const float GaitStride = 3;
    private const int LookUpFor = 1;

    private readonly record struct Stop(float X, TuneAct Act, float Stay);

    private static readonly Stop[][] Scripts =
    [
        [],
        [
            new(.10f, TuneAct.Look, 8), new(.30f, TuneAct.Guitar, 12), new(.50f, TuneAct.Listen, 12),
            new(.68f, TuneAct.Look, 9), new(.85f, TuneAct.Guitar, 11)
        ],
        [
            new(.13f, TuneAct.Look, 8), new(.27f, TuneAct.Type, 12), new(.43f, TuneAct.Listen, 12),
            new(.58f, TuneAct.Tea, 9), new(.76f, TuneAct.Guitar, 12), new(.90f, TuneAct.Look, 8)
        ],
        [
            new(.12f, TuneAct.Look, 8), new(.34f, TuneAct.Warm, 14), new(.54f, TuneAct.Listen, 11),
            new(.72f, TuneAct.Look, 9), new(.86f, TuneAct.Warm, 11)
        ]
    ];

    public static float WorldScreens(int scene) => scene is 2 or 3 ? 2.6f : 3f;

    public static float StopX(int scene, int index) => Scripts[scene][index].X;

    public static int StopCount(int scene) => Scripts[scene].Length;

    public static int FloorRow(int rows) => (int)MathF.Floor(rows * .74f);

    public static int HorizonRow(int rows) => (int)MathF.Floor(rows * .56f);

    public static int HillGround(int cols, int rows, float worldCellX, int seed) =>
        (int)MathF.Floor(FloorRow(rows) + rows * (.035f - .085f * TuneNoise.Terrain(worldCellX / (cols * .42f) + 7.3f, seed + 5)));

    /// <summary>The stop a scene opens on: variant 0 is the first line it appears on, variant 1 the next.</summary>
    private static int StartStop(int scene, int variant) => scene switch
    {
        1 => variant == 0 ? 1 : 2, // hills: guitar, then listen by the lamp
        2 => variant == 0 ? 1 : 2, // room: typing at the desk, then listening to the record
        3 => variant == 0 ? 1 : 2, // snow: warming at the fire, then listening
        _ => 0
    };

    public static TuneStageState Evaluate(int scene, int variant, float t, float local, float wordAge, in FoliaAudio audio,
        bool reduceMotion, int seed, int cols, int rows)
    {
        var state = new TuneStageState
        {
            Scene = scene,
            T = t,
            Local = local,
            Seed = seed,
            Cols = cols,
            Rows = rows,
            Reduce = reduceMotion
        };
        var beatClock = t * 2f + .13f;
        state.BeatPhase = beatClock - MathF.Floor(beatClock);
        state.BeatIndex = (int)MathF.Floor(beatClock);

        if (scene == 0)
        {
            // Flight: the paper plane wanders gently across the sky, always above the valley.
            var x = cols * (.5f + MathF.Sin(t * .21f) * .12f);
            state.WorldCells = cols;
            state.Cam = 0;
            state.View = 0;
            state.ActorWorldX = x;
            state.ActorScreenX = x;
            state.GroundRow = HorizonRow(rows) + MathF.Sin(t * .33f) * rows * .018f;
            state.Act = TuneAct.Fly;
            state.Facing = 1;
            state.Gait = 0;
            state.Excite = 0;
            state.Grounded = false;
            state.Pose = new TunePose
            {
                Arms = TuneArms.Down,
                Flip = false,
                LookUp = local < LookUpFor,
                Mouth = local < .9f,
                Happy = local < .35f
            };
            return state;
        }

        var stops = Scripts[scene];
        var worldScreens = WorldScreens(scene);
        var worldCells = worldScreens * cols;
        var clock = OffsetOf(stops, worldCells, StartStop(scene, variant)) + local;
        var actor = ActorAt(stops, worldCells, clock);
        var average = 0f;
        for (var i = 0; i < 8; i++) average += ActorAt(stops, worldCells, clock - .2f * i).X / 8f;
        var view = Math.Clamp(average * worldCells - .5f * cols, 0, worldCells - cols);
        var cam = MathF.Floor(view);
        var worldX = actor.X * worldCells;
        var screenX = MathF.Round(worldX - view);
        state.WorldCells = worldCells;
        state.View = view;
        state.Cam = cam;
        state.ActorWorldX = worldX;
        state.ActorScreenX = screenX;
        state.Act = actor.Act;
        state.ActAge = actor.Time;
        state.ActLeft = actor.Left;
        state.Gait = actor.Act == TuneAct.Walk
            ? (int)MathF.Floor(actor.Time * WalkSpeed * cols * 115f / MathF.Min(cols, 2 * rows) / GaitStride) & 3
            : 0;
        state.Facing = actor.Act == TuneAct.Walk ? actor.Dir : FacingFor(scene, actor.Act);
        var ground = scene == 1 ? HillGround(cols, rows, worldX, seed) : FloorRow(rows);
        state.GroundRow = ground + .85f;
        state.Grounded = actor.Act != TuneAct.Walk || actor.Dir != 0;
        // A quiet, reduced frame stands still at the opening stop; scenery and actor are frozen there.
        if (reduceMotion)
        {
            state.Excite = 0;
            state.Gait = 0;
            state.Pose = new TunePose { Arms = ArmsFor(scene, actor.Act), Flip = state.Facing < 0, LookUp = true };
            return state;
        }

        var bass = audio.HasSignal ? audio.Bass : 0f;
        var wordPulse = audio.WordPulse;
        var wp = wordAge >= 0 ? MathF.Exp(-wordAge * 1.5f) : 0f;
        var excite = FoliaMath.Clamp01(MathF.Max(MathF.Max(audio.Beat, wordPulse * .82f), MathF.Max(wp * .98f, bass * 2f)));
        state.Excite = excite;
        state.Pose = Mood(state, excite);
        return state;
    }

    private static TunePose Mood(TuneStageState s, float excite)
    {
        var act = s.Act;
        var phase = s.BeatPhase;
        var pose = new TunePose
        {
            Flip = s.Facing < 0,
            LookUp = s.Local < LookUpFor,
            Blink = s.T % 4.3f > 4.15f,
            Side = s.BeatIndex & 1
        };
        if (act == TuneAct.Fly)
        {
            pose.Mouth = s.Local < .9f;
            pose.Happy = s.Local < .35f;
            return pose;
        }

        var canJump = act is TuneAct.Listen or TuneAct.Look or TuneAct.Guitar or TuneAct.Warm;
        if (canJump && excite > .45f)
        {
            var u = Math.Clamp((phase + .15f) / .62f, 0f, 1f);
            pose.Air = (int)MathF.Round(4f * excite * MathF.Sin(MathF.PI * u));
        }

        pose.Dip = act != TuneAct.Walk && excite > .24f && phase < .3f ? 1 : 0;
        if (act is TuneAct.Listen or TuneAct.Look && excite > .42f && phase < .5f)
            pose.Step = (s.BeatIndex & 1) == 0 ? 1 : 3;
        pose.Happy = pose.Air >= 2;
        pose.Mouth = excite > .3f || pose.Air >= 2;

        switch (act)
        {
            case TuneAct.Listen:
                pose.Arms = pose.Air >= 2 ? TuneArms.Up : s.Local < LookUpFor ? TuneArms.Point : excite > .34f ? TuneArms.Wave : TuneArms.Down;
                if (pose.Arms == TuneArms.Wave) pose.Mouth = true;
                break;
            case TuneAct.Look:
                pose.Arms = s.Local < LookUpFor ? TuneArms.Point : TuneArms.Shade;
                pose.Gaze = new[] { 0, -1, 0, 1 }[(int)(s.ActAge / 1.2f) % 4];
                break;
            case TuneAct.Guitar:
                pose.Arms = TuneArms.Strum;
                pose.Dip = pose.Air > 0 ? 0 : (s.BeatPhase < .3f ? 1 : 0);
                break;
            case TuneAct.Type:
                pose.Arms = TuneArms.Type;
                pose.LookUp = false;
                break;
            case TuneAct.Tea:
                pose.Arms = TuneArms.Hold;
                pose.Sip = s.ActAge % 3f > 2f;
                pose.LookUp = s.Local < .6f;
                break;
            case TuneAct.Warm:
                pose.Arms = TuneArms.Out;
                break;
            case TuneAct.Walk:
                pose.Arms = TuneArms.Down;
                pose.LookUp = s.Local < .5f;
                break;
        }

        return pose;
    }

    private static TuneArms ArmsFor(int scene, TuneAct act) => act switch
    {
        TuneAct.Listen => TuneArms.Down,
        TuneAct.Look => TuneArms.Down,
        TuneAct.Guitar => TuneArms.Strum,
        TuneAct.Type => TuneArms.Type,
        TuneAct.Tea => TuneArms.Hold,
        TuneAct.Warm => TuneArms.Out,
        _ => TuneArms.Down
    };

    private static int FacingFor(int scene, TuneAct act) => act switch
    {
        TuneAct.Look => scene is 2 or 3 ? -1 : 1,
        TuneAct.Warm => 1,
        _ => 1
    };

    private readonly record struct Walk(float X, TuneAct Act, int Dir, float Time, float Left);

    private static float OffsetOf(Stop[] stops, float world, int stopIndex)
    {
        var total = 0f;
        for (var i = 0; i < stopIndex; i++)
            total += stops[i].Stay + MathF.Abs(stops[(i + 1) % stops.Length].X - stops[i].X) * world / WalkSpeed;
        return total;
    }

    private static Walk ActorAt(Stop[] stops, float world, float time)
    {
        if (stops.Length == 0) return new Walk(.5f, TuneAct.Fly, 0, 0, float.PositiveInfinity);
        var walk = (int i) => (stops[(i + 1) % stops.Length].X - stops[i].X) * world / WalkSpeed;
        var duration = 0f;
        for (var i = 0; i < stops.Length; i++) duration += stops[i].Stay + MathF.Abs(walk(i));
        var t = duration > .001f ? time % duration : 0f;
        if (t < 0) t += duration;
        for (var i = 0; i < stops.Length; i++)
        {
            var stop = stops[i];
            if (t < stop.Stay) return new Walk(stop.X, stop.Act, 0, t, stop.Stay - t);
            t -= stop.Stay;
            var length = MathF.Abs(walk(i));
            var direction = MathF.Sign(walk(i));
            if (t < length) return new Walk(stop.X + direction * WalkSpeed * t / world, TuneAct.Walk, (int)direction, t, length - t);
            t -= length;
        }

        return new Walk(stops[0].X, stops[0].Act, 0, 0, stops[0].Stay);
    }
}
