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
            new HashSet<int> { 0, 1, 4, 5, 7 });
        Assert.Equal(new[] { 0, 1, 4, 5, 7 }, units.Select(u => u.Start));
        Assert.Equal(3, units[1].Length);
        Assert.False(units[^1].IsEmphasized); // trailing space
        Assert.All(units[..^1], u => Assert.True(u.IsEmphasized));
        Assert.True(units[0].LiftStartMs < units[1].LiftStartMs);
        Assert.True(units[0].GlowProgress(600) > 0);
        Assert.Equal(0, units[0].GlowProgress(1500));
        Assert.Equal(0, units[0].Lift(99));
    }

    [Fact]
    public void AdjacentAlphabeticSyllablesKeepTheirHighlightTimes()
    {
        var units = Plan(new("a", 0, 300), new("mor ", 300, 1050), new("mi", 1060, 1280));
        Assert.All(units.Take(4), u => Assert.True(u.IsEmphasized));
        Assert.Equal(300, units[1].StartTimeMs);
        Assert.Equal(0, units[1].HighlightProgress(299));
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
        Assert.Equal(0, units[1].Lift(599));
        Assert.InRange(units[1].Lift(1100), .0249, .0251);
        Assert.True(Assert.Single(Plan(new LyricsWord(phrase[..1], 100, 1100))).IsEmphasized);
    }

    [Fact]
    public void HeldCjkSyllablesHaveIndependentEnvelopes()
    {
        var units = Plan(new LyricsWord("\u98ce\u6765", 0, 3000));
        Assert.All(units, u => Assert.True(u.IsEmphasized));
        Assert.True(units[0].GlowProgress(700) > 0);
        Assert.Equal(0, units[1].GlowProgress(700));
        Assert.Equal(0, units[0].GlowProgress(2200));
        Assert.True(units[1].GlowProgress(2200) > 0);
    }

    [Theory]
    [InlineData("I", 2400, false)]
    [InlineData("tonight", 999, false)]
    [InlineData("tonight", 1000, true)]
    [InlineData("tomorrow", 4200, false)]
    public void WesternEligibilityUsesTheWholeWord(string text, int duration, bool expected)
    {
        Assert.All(Plan(new LyricsWord(text, 0, duration)), u => Assert.Equal(expected, u.IsEmphasized));
    }

    [Fact]
    public void LongSyllableInsideLongWordIsNotEmphasizedOnItsOwn()
    {
        var units = Plan(new("to", 0, 1500), new("morrow", 1500, 1800));
        Assert.All(units, u => Assert.False(u.IsEmphasized));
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
        HashSet<int> clusters = [0, 1];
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
        Assert.Equal(1, units[^1].HighlightProgress(2000));
        Assert.True(double.IsFinite(units[^1].Lift(2000)));
    }

    private static LyricAnimationTiming[] Plan(params LyricsWord[] words) =>
        LyricAnimationTiming.Create(words, 2, Enumerable.Range(0, words.Sum(w => w.Text.Length)).ToHashSet());
}
