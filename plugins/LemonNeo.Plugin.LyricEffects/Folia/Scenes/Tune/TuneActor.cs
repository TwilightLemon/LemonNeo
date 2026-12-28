using SkiaSharp;

namespace LemonNeo.Plugin.LyricEffects.Folia.Scenes.Tune;

/// <summary>
/// The little traveler as 48 x 48 pixel art: a hooded orange cloak, cream face and scarf, dark legs with boots, plus
/// the walk cycle, mood arms, the paper plane it rides over the valley, a guitar, a laptop, a mug and a scene hat.
/// The sheet is drawn into a scratch pixel map on every frame (the art is small), then blitted as crisp rectangles
/// anchored at the figure's feet, with an ink rim on light paper so pale colours stay readable.
/// </summary>
internal static class TuneActor
{
    private const int Sheet = 48;
    private const int GroundArt = 22;

    private const uint Orange = 0xFFE0824F;
    private const uint OrangeShade = 0xFFB65F3C;
    private const uint OrangeDeep = 0xFF8F4930;
    private const uint Cream = 0xFFF6EAD6;
    private const uint CreamShade = 0xFFD9C8AE;
    private const uint Dark = 0xFF2E2C36;
    private const uint Gray = 0xFF9BA1AC;
    private const uint Brown = 0xFF8B5E3C;
    private const uint BrownDark = 0xFF5C3D28;
    private const uint Scarf = 0xFFF4CD82;
    private const uint ScarfShade = 0xFFD4A356;
    private const uint Hat = 0xFFF0E7D6;
    private const uint Rose = 0xFFD9665C;
    private const uint Blue = 0xFF93BBE6;
    private const uint Leaf = 0xFF8CBF6C;
    private const uint Wood = 0xFFA97746;
    private const uint Laptop = 0xFFC3CCD8;
    private const uint LaptopDark = 0xFF6E7785;
    private const uint Screen = 0xFFA7E2F0;
    private const uint Outline = 0x80201C28;

    public static void Draw(SKCanvas canvas, TuneStageState s, float width, float height, uint[] sprite,
        FoliaPalette palette)
    {
        Build(s, sprite);
        var px = MathF.Min(width, height) / 115f;
        var cellW = width / s.Cols;
        var cellH = height / s.Rows;
        var anchorX = (s.ActorScreenX + .5f) * cellW;
        var anchorY = s.GroundRow * cellH;
        var top = anchorY - GroundArt * px - s.Pose.Air * px;
        var left = anchorX - 24 * px;

        using var paint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };
        var rim = s.Pose.Flip ? palette.Ink : palette.Ink;
        if (palette.Light)
        {
            paint.Color = new SKColor(rim.Red, rim.Green, rim.Blue, 128);
            for (var y = 0; y < Sheet; y++)
            {
                for (var x = 0; x < Sheet; x++)
                {
                    if (sprite[y * Sheet + x] != 0) continue;
                    var solid = (x > 0 && sprite[y * Sheet + x - 1] != 0) || (x < Sheet - 1 && sprite[y * Sheet + x + 1] != 0) ||
                                (y > 0 && sprite[(y - 1) * Sheet + x] != 0) || (y < Sheet - 1 && sprite[(y + 1) * Sheet + x] != 0);
                    if (!solid) continue;
                    var sx0 = (int)MathF.Round(left + x * px);
                    var sx1 = (int)MathF.Round(left + (x + 1) * px);
                    var sy0 = (int)MathF.Round(top + y * px);
                    var sy1 = (int)MathF.Round(top + (y + 1) * px);
                    if (sx1 > sx0 && sy1 > sy0) canvas.DrawRect(sx0, sy0, sx1 - sx0, sy1 - sy0, paint);
                }
            }
        }

        for (var y = 0; y < Sheet; y++)
        {
            var sx0 = (int)MathF.Round(left + 0 * px);
            var sx1 = 0;
            var sy0 = (int)MathF.Round(top + y * px);
            var sy1 = (int)MathF.Round(top + (y + 1) * px);
            if (sy1 <= sy0) continue;
            var x = 0;
            while (x < Sheet)
            {
                var color = sprite[y * Sheet + x];
                if (color == 0)
                {
                    x++;
                    continue;
                }

                var end = x + 1;
                while (end < Sheet && sprite[y * Sheet + end] == color) end++;
                sx0 = (int)MathF.Round(left + x * px);
                sx1 = (int)MathF.Round(left + end * px);
                if (sx1 > sx0)
                {
                    paint.Color = ToColor(color);
                    canvas.DrawRect(sx0, sy0, sx1 - sx0, sy1 - sy0, paint);
                }

                x = end;
            }
        }
    }

    private static SKColor ToColor(uint argb) =>
        new((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb, (byte)(argb >> 24));

    private static void Build(TuneStageState s, uint[] sprite)
    {
        Array.Clear(sprite);
        var flip = s.Pose.Flip;
        var act = s.Act;
        var pose = s.Pose;
        var t = s.T;
        var gait = act == TuneAct.Walk ? s.Gait : pose.Step;
        var rise = gait & 1;
        var ty = act switch
        {
            TuneAct.Fly => 10 + pose.Dip,
            TuneAct.Type => 8 + pose.Dip,
            TuneAct.Warm => 14 + pose.Dip,
            _ => 12 - rise + pose.Dip
        };

        void R(int x, int y, int w, int h, uint color)
        {
            if (flip) x = Sheet - x - w;
            var x0 = Math.Max(0, x);
            var y0 = Math.Max(0, y);
            var x1 = Math.Min(Sheet, x + w);
            var y1 = Math.Min(Sheet, y + h);
            for (var yy = y0; yy < y1; yy++)
            for (var xx = x0; xx < x1; xx++)
                sprite[yy * Sheet + xx] = color;
        }

        void P(int x, int y, uint color) => R(x, y, 1, 1, color);

        // Paper plane first: the traveler sits on its upper wing.
        if (act == TuneAct.Fly) DrawPlane(R, t, ty);

        var bodyTop = ty;
        var leftLift = gait == 1;
        var rightLift = gait == 3;

        // Legs and boots (skipped while sitting by the fire; typing legs are tucked behind the desk).
        if (act is not TuneAct.Warm)
        {
            var legTop = bodyTop + 8;
            var legHeight = act switch
            {
                TuneAct.Type => 2,
                TuneAct.Fly => 2,
                _ => 2
            };
            if (act is TuneAct.Type or TuneAct.Fly)
            {
                R(20, legTop, 2, legHeight, Dark);
                R(25, legTop, 2, legHeight, Dark);
            }
            else
            {
                var lb = 21 - (leftLift ? 2 : 0);
                var rb = 21 - (rightLift ? 2 : 0);
                if (lb >= legTop)
                {
                    R(20, legTop, 2, Math.Max(1, lb - legTop), Dark);
                    R(20, lb, 2, 1, Brown);
                }

                if (rb >= legTop)
                {
                    R(25, legTop, 2, Math.Max(1, rb - legTop), Dark);
                    R(25, rb, 2, 1, Brown);
                }
            }
        }

        // Scarf tail streaming behind the body (longer on the plane, where the wind catches it).
        if (act == TuneAct.Fly)
        {
            for (var k = 0; k < 10; k++)
            {
                var x = 17 - k;
                var y = ty + 5 + (int)MathF.Round(MathF.Sin(t * 6f - k * .7f) * 1.2f) + (k > 6 ? 1 : 0);
                P(x, y, k % 3 == 2 ? ScarfShade : Scarf);
                if (k < 6) P(x, y + 1, k % 3 == 2 ? Scarf : ScarfShade);
            }
        }
        else if (act is not TuneAct.Type)
        {
            for (var k = 0; k < 3; k++)
            {
                var wave = (int)MathF.Round(MathF.Sin(t * 4.6f + k * .9f) * (k == 0 ? .6f : 1.1f));
                P(30 + k, ty + 5 + k + wave, k == 1 ? ScarfShade : Scarf);
            }
        }

        // Cloak / hood: a rounded orange body with a shaded inner hood.
        R(21, ty, 6, 1, Orange);
        R(19, ty + 1, 10, 1, Orange);
        R(18, ty + 2, 12, 1, Orange);
        R(20, ty + 2, 8, 1, OrangeShade);
        R(18, ty + 3, 12, 4, Orange);
        R(21, ty + 3, 6, 3, Cream);
        R(20, ty + 3, 2, 3, Orange);
        R(26, ty + 3, 2, 3, Orange);
        R(18, ty + 7, 12, 1, OrangeShade);

        // Face: eyes, blush and mouth.
        var eyeY = ty + 3 - (pose.LookUp ? 1 : 0);
        if (pose.Happy)
        {
            P(21, eyeY + 1, Dark);
            P(22, eyeY, Dark);
            P(23, eyeY + 1, Dark);
            P(24, eyeY + 1, Dark);
            P(25, eyeY, Dark);
            P(26, eyeY + 1, Dark);
        }
        else
        {
            var g = Math.Clamp(pose.Gaze, -1, 1);
            var eh = pose.Blink ? 1 : 2;
            R(22 + g, eyeY + (pose.Blink ? 1 : 0), 1, eh, Dark);
            R(25 + g, eyeY + (pose.Blink ? 1 : 0), 1, eh, Dark);
        }

        P(21, ty + 5, Rose);
        P(26, ty + 5, Rose);
        if (pose.Mouth) R(23, ty + 5, 2, 1, Dark);

        // Scarf band around the neck.
        R(19, ty + 6, 10, 1, Scarf);
        R(19, ty + 6, 2, 1, ScarfShade);

        // Scene hat.
        if (act != TuneAct.Fly)
        {
            if (s.Scene == 3)
            {
                R(23, ty - 3, 2, 1, Rose);
                R(22, ty - 2, 4, 1, Hat);
                R(20, ty - 1, 8, 1, Hat);
                R(19, ty, 10, 1, s.Pose.Happy ? Rose : Hat);
            }
            else if (s.Scene == 1)
            {
                R(22, ty - 2, 4, 1, Hat);
                R(21, ty - 1, 6, 1, Rose);
                R(19, ty, 10, 1, Wood);
            }
        }
        else
        {
            // Aviator goggles pushed up on the hood.
            R(20, ty + 1, 8, 1, Dark);
            R(22, ty, 2, 1, Blue);
            R(25, ty, 2, 1, Blue);
            P(22, ty, Cream);
            P(25, ty, Cream);
        }

        // Arms & hands, relative to the cloak.
        void ArmDown(bool left)
        {
            var swing = gait == 1 ? -1 : gait == 3 ? 1 : 0;
            var y = ty + 4 + (left ? swing : -swing);
            if (left) R(16, y, 2, 2, OrangeShade);
            else R(30, y, 2, 2, OrangeShade);
        }

        switch (pose.Arms)
        {
            case TuneArms.Wave:
                ArmDown(true);
                R(30, ty + 3, 1, 2, OrangeShade);
                R(30 + pose.Side, ty + 1, 2, 2, Cream);
                break;
            case TuneArms.Point:
                ArmDown(true);
                R(30, ty + 2, 1, 2, OrangeShade);
                R(31, ty + 1, 2, 2, Cream);
                break;
            case TuneArms.Up:
                R(17, ty + 1, 1, 2, OrangeShade);
                R(30, ty + 1, 1, 2, OrangeShade);
                R(15, ty - 1, 2, 2, Cream);
                R(31, ty - 1, 2, 2, Cream);
                break;
            case TuneArms.Hold:
                ArmDown(true);
                break;
            case TuneArms.Out:
                var reach = (int)MathF.Round(MathF.Sin(t * 3.2f) * .6f);
                R(16, ty + 4, 2, 2, OrangeShade);
                R(30, ty + 4, 2, 2, OrangeShade);
                R(14, ty + 3 + reach, 2, 2, Cream);
                R(32, ty + 3 - reach, 2, 2, Cream);
                R(30, ty + 4, 1, 2, OrangeShade);
                break;
            case TuneArms.Type:
                R(18, ty + 5, 2, 2, OrangeShade);
                R(28, ty + 5, 2, 2, OrangeShade);
                break;
            case TuneArms.Strum:
                R(16, ty + 5, 2, 2, OrangeShade);
                R(30, ty + 4, 2, 2, OrangeShade);
                break;
            case TuneArms.Shade:
                ArmDown(true);
                R(30, ty + 3, 1, 2, OrangeShade);
                R(29, ty + 1, 3, 1, Cream);
                R(29, ty + 2, 3, 1, Cream);
                break;
            default:
                ArmDown(true);
                ArmDown(false);
                break;
        }

        // Held and worn props.
        if (pose.Arms == TuneArms.Hold)
        {
            var sip = pose.Sip;
            var mx = sip ? 24 : 27;
            var my = sip ? ty + 2 : ty + 3;
            R(mx, my, 2, 3, Cream);
            P(mx + 2, my + 1, CreamShade);
            P(mx, my + 1, Rose);
            R(sip ? 25 : 26, ty + 5, 2, 2, OrangeShade);
        }
        else if (pose.Arms == TuneArms.Out)
        {
            // A mug set down on the snow beside the fire.
            R(31, ty + 7, 2, 2, Cream);
            P(33, ty + 8, CreamShade);
            P(31, ty + 7, Rose);
        }

        if (pose.Arms == TuneArms.Type)
        {
            // An open laptop seen from behind; its screen throws a cool glint.
            R(21, ty + 3, 8, 1, Laptop);
            R(20, ty + 4, 10, 4, LaptopDark);
            R(21, ty + 4, 8, 1, Laptop);
            R(23, ty + 5, 4, 1, Screen);
            R(24, ty + 6, 2, 1, Screen);
            R(18, ty + 7, 14, 1, LaptopDark);
        }

        if (pose.Arms == TuneArms.Strum)
        {
            var strum = pose.Dip;
            // Neck and headstock.
            R(27, ty + 2, 10, 2, Brown);
            R(36, ty + 1, 3, 2, BrownDark);
            R(38, ty + 1, 1, 3, CreamShade);
            // Body with soundhole and bridge.
            R(19, ty + 4, 7, 1, Cream);
            R(17, ty + 5, 10, 1, Cream);
            R(16, ty + 6, 12, 2, Cream);
            R(17, ty + 8, 10, 1, CreamShade);
            R(19, ty + 9, 6, 1, Wood);
            R(20, ty + 6, 2, 2, Dark);
            R(22, ty + 8, 3, 1, Dark);
            R(29, ty + 3, 2, 2, Cream);
            R(22, ty + 4 + strum, 2, 2, Orange);
            R(24, ty + 2, 1, 4, CreamShade);
        }

        // Headphones over the hood in the room.
        if (s.Scene == 2)
        {
            R(20, ty - 1, 8, 1, Dark);
            R(19, ty, 2, 1, Dark);
            R(27, ty, 2, 1, Dark);
            R(16, ty + 2, 2, 3, Dark);
            R(30, ty + 2, 2, 3, Dark);
            var lit = act == TuneAct.Listen ? pose.Happy || pose.Air > 0 : false;
            P(16, ty + 3, lit ? Scarf : ScarfShade);
            P(31, ty + 3, lit ? Scarf : ScarfShade);
        }

        if (act == TuneAct.Fly) DrawPlaneTop(R, t, ty);
    }

    /// <summary>The paper plane under the traveler: folded wing, shaded keel, wooden nose and a spinning propeller.</summary>
    private static void DrawPlane(Action<int, int, int, int, uint> r, float t, int ty)
    {
        // ty is the seated traveler's top row; the plane's wing spans rows ty+3 .. ty+12.
        var y = ty + 2;
        // Tail fin at the back.
        r(5, y + 2, 2, 4, CreamShade);
        r(7, y + 3, 3, 4, Cream);
        r(9, y + 4, 3, 4, Cream);
        // Swept upper wing: a long tapering triangle from tail to nose.
        r(25, y, 7, 1, Cream);
        r(22, y + 1, 12, 1, Cream);
        r(18, y + 2, 19, 1, Cream);
        r(14, y + 3, 26, 1, Cream);
        r(10, y + 4, 32, 1, Cream);
        r(8, y + 5, 36, 1, Cream);
        // Folded keel and belly.
        r(9, y + 6, 35, 1, CreamShade);
        r(11, y + 7, 31, 1, CreamShade);
        r(14, y + 8, 24, 1, CreamShade);
        r(18, y + 9, 16, 1, CreamShade);
        r(21, y + 10, 10, 1, Wood);
        // Wing fold line and nose tip.
        for (var i = 0; i < 12; i++) r(20 + i, y + 2 + (i >> 2), 1, 1, CreamShade);
        r(43, y + 4, 2, 2, Brown);
        r(44, y + 5, 1, 1, BrownDark);
        // Propeller, two frames.
        r(45, y + 4, 1, 3, BrownDark);
        var spin = (int)MathF.Floor(t * 12f) & 1;
        if (spin == 0) r(46, y, 1, 11, Gray);
        else
        {
            r(46, y + 2, 1, 7, Gray);
            r(45, y + 5, 2, 1, Gray);
        }
    }

    private static void DrawPlaneTop(Action<int, int, int, int, uint> r, float t, int ty)
    {
        // A bright rim on the upper wing where the moon catches it, and a little luggage strap.
        var y = ty + 2;
        r(11, y + 4, 3, 1, Cream);
        r(16, y + 3, 2, 1, Cream);
        r(41, y + 4, 2, 1, Hat);
    }
}
