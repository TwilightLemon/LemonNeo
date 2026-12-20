using LemonNeo.Core.Lyrics;
using LemonNeo.Desktop.Controls.Lyrics;
using Xunit;

namespace LemonNeo.Desktop.Tests;

public class LyricAnimationTests
{
    [Fact]
    public void HeldWordMovesShapedClustersTogether()
    {
        // The font shaped "ffi" as a single glyph, and the accent modifies the e.
        var units = LyricAnimationTiming.Create([new("office\u0301 ", 100, 1500)], 2,
            new Dictionary<int, double> { [0] = 1, [1] = 2, [4] = 1, [5] = 1, [7] = .5 });
        Assert.Equal(new[] { 0, 1, 4, 5, 7 }, units.Select(u => u.Start));
        Assert.Equal(3, units[1].Length);
        Assert.Equal(380, units[1].StartTimeMs);
        Assert.Equal(940, units[1].EndTimeMs);
        Assert.False(units[^1].IsEmphasized); // trailing space
        Assert.All(units[..^1], u => Assert.True(u.IsEmphasized));
        Assert.True(units[0].Sample(220).Glow > units[1].Sample(220).Glow);
        Assert.True(units[0].Sample(550).Glow < units[1].Sample(550).Glow);
        Assert.True(units[0].Sample(600).Glow > 0);
        Assert.Equal(0, units[0].Sample(1500).Glow);
        Assert.Equal(0, units[0].Sample(99).Lift);
    }

    [Theory]
    [InlineData("anymore")]
    [InlineData("love")]
    [InlineData("me")]
    [InlineData("stars")]
    public void HeldLettersOverlapAsTheWaveTravelsAcrossTheWord(string text)
    {
        var units = Plan(new LyricsWord(text, 100, 1840));
        Assert.All(units, unit => Assert.True(unit.IsEmphasized));
        for (var time = 100; time <= 1840; time += 10)
        {
            var heights = units.Select(u => u.Sample(time).Lift).ToArray();
            // Longer words have closer neighbours along the wave.
            var maxStep = Math.Min(.065, .20 / units.Length + .005);
            for (var i = 1; i < heights.Length; i++)
                Assert.InRange(Math.Abs(heights[i] - heights[i - 1]), 0, maxStep);
            if (time >= 1400) Assert.InRange(heights.Max() - heights.Min(), 0, .03);
        }

        Assert.InRange(units[0].Sample(250).Lift, .001, .035);
        Assert.Equal(0, units[^1].Sample(250).Lift);
        Assert.Equal(0, units[^1].Sample(250).Glow);
        Assert.True(units[1].Sample(540).Lift > .03);
        Assert.True(units[0].Sample(540).Lift > units[^1].Sample(540).Lift + .05);
        Assert.True(units[0].Sample(1420).Lift < units[^1].Sample(1420).Lift);
        Assert.All(units, unit =>
        {
            Assert.Equal((0d, 0d, 0d, 1d), unit.Sample(100));
            Assert.True(unit.Sample(1100).Lift > .08);
            Assert.Equal(units[0].Sample(970).Scale, unit.Sample(970).Scale);
            Assert.Equal((1d, .05, 0d, 1d), unit.Sample(1840));
        });
    }

    [Fact]
    public void EarlySweepMovesNearbyLettersAndLeavesTheEndAtRest()
    {
        var units = Plan(new LyricsWord("anymore", 0, 2200));
        var early = units.Select(u => u.Sample(550)).ToArray();
        Assert.True(early[0].Lift > .10);
        Assert.True(early[1].Lift > .08);
        Assert.True(early[2].Lift > .06);
        Assert.True(early[5].Lift < .015);
        Assert.Equal(0, early[6].Lift);
        Assert.Equal(0, early[6].Glow);
        Assert.True(units[6].Sample(1500).Lift > units[0].Sample(1500).Lift);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(2200)]
    [InlineData(6000)]
    public void LiftBuildsGraduallyOverTheHold(int duration)
    {
        var units = Plan(new LyricsWord("love", 0, duration));
        var lead = units[0];
        var crest = Enumerable.Range(0, duration + 1).MaxBy(time => lead.Sample(time).Lift);
        Assert.InRange(crest, duration * .33, duration * .48);
        Assert.True(lead.Sample(crest).Lift > units[^1].Sample(crest).Lift);

        // At 90 px, a 60 Hz frame should move each letter less than one pixel.
        foreach (var unit in units)
        {
            for (var t = 0; t < duration; t += 16)
            {
                var step = unit.Sample(t + 1000d / 60).Lift - unit.Sample(t).Lift;
                Assert.True(Math.Abs(step) * 90 < 1);
            }
        }
    }

    [Fact]
    public void SustainedNoteKeepsItsHeightWithoutAnEarlyJump()
    {
        var shortHold = Plan(new LyricsWord("love", 0, 1000));
        var longHold = Plan(new LyricsWord("love", 0, 2200));
        var lead = longHold[0];
        Assert.InRange(lead.Sample(240).Lift, .02, .05);
        Assert.InRange(lead.Sample(900).Lift, .13, .17);
        Assert.True(lead.Sample(900).Lift > shortHold[0].Sample(410).Lift + .025);
        Assert.InRange(longHold[^1].Sample(900).Lift, .04, .07);
        Assert.True(longHold[^1].Sample(1400).Lift > .10);
        Assert.Equal(.05, lead.Sample(2200).Lift);
    }

    [Fact]
    public void SharedLiftCrossesSyllablesWhileTheMaskKeepsTheirTimestamps()
    {
        var units = Plan(new("a", 0, 250), new("ny", 250, 500), new("more", 500, 1400));
        Assert.Equal(0, units[^1].Sample(490).Highlight);
        Assert.True(units[3].Sample(490).Lift > .08);
        Assert.True(units[^1].Sample(490).Lift < .02);
        Assert.True(units[0].Sample(490).Glow > 0);
        Assert.Equal(1, units[2].Sample(500).Highlight);
        Assert.Equal(0, units[3].Sample(500).Highlight);
        Assert.True(units[3].Sample(950).Highlight > .5);
        Assert.All(units, u => Assert.InRange(Math.Abs(u.Sample(501).Lift - u.Sample(499).Lift), 0, .001));
    }

    [Fact]
    public void IndividuallyTimedCjkKeepsTheEntireHoldIncludingPunctuatedEndings()
    {
        var units = Plan(new("\u6211", 0, 180), new("\u7231\uff0c", 180, 1430), new("\u4f60", 1430, 1750));
        var held = Assert.Single(units, unit => unit.IsEmphasized);
        Assert.Equal(1, held.Start);
        Assert.Equal(180, held.StartTimeMs);
        Assert.Equal(1430, held.EndTimeMs);
        Assert.Equal(0, held.Sample(179).Lift);
        Assert.True(held.Sample(805).Glow > .9);
    }

    [Fact]
    public void ExplicitDurationMultiplierStillControlsSensitivity()
    {
        var units = LyricAnimationTiming.Create([new("stars", 0, 1740)], 4,
            Enumerable.Range(0, 5).ToDictionary(i => i, _ => 1d));
        Assert.False(Assert.Single(units).IsEmphasized);
    }

    [Fact]
    public void AdjacentAlphabeticSyllablesKeepTheirHighlightTimes()
    {
        var units = Plan(new("a", 0, 300), new("mor ", 300, 1050), new("mi", 1060, 1280));
        Assert.All(units.Take(4), u => Assert.True(u.IsEmphasized));
        Assert.Equal(300, units[1].StartTimeMs);
        Assert.Equal(0, units[1].Sample(299).Highlight);
        Assert.False(units[^1].IsEmphasized);
    }

    [Theory]
    [InlineData("春风来")]
    [InlineData("さくら")]
    [InlineData("그리워")]
    public void CjkPhraseFollowsEachSyllable(string phrase)
    {
        var units = Plan(new LyricsWord(phrase, 100, 1600));
        Assert.Equal(3, units.Length);
        Assert.All(units, u => Assert.False(u.IsEmphasized));
        Assert.Equal(600, units[1].StartTimeMs);
        Assert.Equal(0, units[1].Sample(599).Lift);
        Assert.InRange(units[1].Sample(1100).Lift, .0249, .0251);
        Assert.True(Assert.Single(Plan(new LyricsWord(phrase[..1], 100, 1100))).IsEmphasized);
    }

    [Fact]
    public void HeldCjkSyllablesHaveIndependentEnvelopes()
    {
        var units = Plan(new LyricsWord("\u98ce\u6765", 0, 3000));
        Assert.All(units, u => Assert.True(u.IsEmphasized));
        Assert.True(units[0].Sample(700).Glow > 0);
        Assert.Equal(0, units[1].Sample(700).Glow);
        Assert.Equal(0, units[0].Sample(2200).Glow);
        Assert.True(units[1].Sample(2200).Glow > 0);
    }

    [Theory]
    [InlineData("I", 1100, false)]
    [InlineData("I", 2400, true)]
    [InlineData("tonight", 999, false)]
    [InlineData("tonight", 1000, true)]
    [InlineData("tomorrow", 1200, false)]
    [InlineData("tomorrow", 4200, true)]
    public void WesternEligibilityUsesTheWholeWord(string text, int duration, bool expected)
    {
        Assert.All(Plan(new LyricsWord(text, 0, duration)), u => Assert.Equal(expected, u.IsEmphasized));
    }

    [Fact]
    public void OnlyASustainedSyllableInALongWordIsEmphasized()
    {
        var units = Plan(new("to", 0, 1500), new("morrow", 1500, 1800));
        Assert.All(units[..2], u => Assert.True(u.IsEmphasized));
        Assert.False(units[2].IsEmphasized);
    }

    [Fact]
    public void ProviderTokenCanEndOneWordAndStartAnother()
    {
        var units = Plan(new("su", 0, 250), new("gar so", 250, 1750));
        // Three of the five sung letters in the second token belong to "sugar".
        Assert.All(units.Take(5), u => Assert.True(u.IsEmphasized));
        Assert.Equal(1150, units[4].EndTimeMs);
        Assert.Equal(1150, units[6].StartTimeMs);
        Assert.False(units[6].IsEmphasized);
    }

    [Fact]
    public void ApostropheJoinsTheSyllablesEvenAcrossAShortRest()
    {
        var units = Plan(new("don", 0, 600), new("'t", 700, 1150));
        Assert.All(units, u => Assert.True(u.IsEmphasized));
        Assert.Equal(700, units[3].StartTimeMs);
    }

    [Fact]
    public void ReadingMatchedToCjkWordPreservesItsHold()
    {
        LyricsWord[] words = [new("未来", 100, 1500)];
        var clusters = new Dictionary<int, double> { [0] = 1, [1] = 1 };
        Assert.All(LyricAnimationTiming.Create(words, 2, clusters, new HashSet<(int, int)> { (100, 1500) }),
            u => Assert.True(u.IsEmphasized));
        Assert.All(LyricAnimationTiming.Create(words, 2, clusters, new HashSet<(int, int)> { (200, 1500) }),
            u => Assert.False(u.IsEmphasized));
    }

    [Fact]
    public void MixedScriptGivesEachCjkGraphemeItsOwnInterval()
    {
        var units = Plan(new LyricsWord("go𠮷한", 0, 2400));
        Assert.Equal(new[] { 0, 1, 2, 4 }, units.Select(u => u.Start));
        Assert.Equal(2, units[2].Length);
        Assert.True(units[0].IsEmphasized);
        Assert.False(units[2].IsEmphasized);
        Assert.Equal(1200, units[2].StartTimeMs);
        Assert.Equal(1800, units[3].StartTimeMs);
    }

    [Fact]
    public void SilenceBetweenSyllablesCannotCreateAHold()
    {
        var units = Plan(new("a", 0, 250), new("mor", 2000, 2500));
        Assert.All(units, u => Assert.False(u.IsEmphasized));
    }

    [Fact]
    public void UntimedAndSilentFragmentsDoNotGlow()
    {
        var units = Plan(new("", 0, 0), new("!", 0, 2000), new("a", 2000, 1900));
        Assert.Equal(2, units.Length);
        Assert.All(units, u => Assert.False(u.IsEmphasized));
        Assert.Equal(1, units[^1].Sample(2000).Highlight);
        Assert.True(double.IsFinite(units[^1].Sample(2000).Lift));
    }

    private static LyricAnimationTiming[] Plan(params LyricsWord[] words) =>
        LyricAnimationTiming.Create(words, LyricAnimationTiming.DefaultDurationMultiplier,
            Enumerable.Range(0, words.Sum(w => w.Text.Length)).ToDictionary(i => i, _ => 1d));
}
