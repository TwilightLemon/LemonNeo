using System.Text.Json;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Playback;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class MixerProcessorTests
{
    [Fact]
    public void StereoFiltersMatchTwoIndependentMonoStreamsAcrossBlocks()
    {
        const int rate = 96000;
        var stereo = new MixerProcessor(rate, 2);
        var left = new MixerProcessor(rate, 1);
        var right = new MixerProcessor(rate, 1);
        var profile = new DecodeProfile
        {
            Parametric = true,
            Bands = [new(120, 4, .7, EqFilter.LowShelf), new(1000, -3, 2)],
            Correction = new("Headset", [new(5000, 1.5, 1, EqFilter.HighShelf)], -2)
        };
        var random = new Random(57);
        foreach (var next in new[] { profile, profile with { PreampDb = -6, AutoPreamp = false }, new DecodeProfile() })
        {
            stereo.Configure(next);
            left.Configure(next);
            right.Configure(next);
            for (var block = 0; block < 4; block++)
            {
                var l = new float[317];
                var r = new float[317];
                var samples = new float[l.Length * 2];
                for (var i = 0; i < l.Length; i++)
                {
                    samples[i * 2] = l[i] = random.NextSingle() - .5f;
                    samples[i * 2 + 1] = r[i] = random.NextSingle() - .5f;
                }
                stereo.Process(samples);
                left.Process(l);
                right.Process(r);
                for (var i = 0; i < l.Length; i++)
                {
                    Assert.Equal(l[i], samples[i * 2]);
                    Assert.Equal(r[i], samples[i * 2 + 1]);
                }
            }
        }
    }

    [Theory]
    [InlineData(44100, EqFilter.Peak)]
    [InlineData(48000, EqFilter.LowShelf)]
    [InlineData(96000, EqFilter.HighShelf)]
    public void PcmGainMatchesPlottedResponse(int rate, EqFilter kind)
    {
        var profile = new DecodeProfile
        {
            Parametric = true, AutoPreamp = false, PreampDb = -2,
            Bands = [new(1000, 6, .71, kind), new(3500, -4, 2)],
            Correction = new("Headset", [new(250, 3, 1)], -3, 50)
        };
        var response = new EqualizerResponse(profile, rate);
        foreach (var frequency in new[] { 100, 1000, 3500, 15000 })
        {
            var processor = new MixerProcessor(rate, 1);
            processor.Configure(profile);
            processor.Reset();
            var samples = Enumerable.Range(0, rate / 5)
                .Select(i => (float)(.1 * Math.Sin(Math.Tau * frequency * i / rate))).ToArray();
            processor.Process(samples);
            var power = samples.Skip(rate / 10).Average(x => (double)x * x);
            Assert.Equal(response.GainAt(frequency) - 3.5, 10 * Math.Log10(power / .005), 4);
        }
    }

    [Fact]
    public void AutomaticHeadroomIncludesBothCurvesAndDoesNotDoubleCountImportGain()
    {
        var profile = new DecodeProfile
        {
            Gains = DecodeProfile.Flat.SetItem(8, 4),
            Correction = new("Headset", [new(1000, 6, 4)], -6, 50)
        };
        Assert.Equal(-7, new EqualizerResponse(profile, 48000).PreampDb(), 5);
        var off = profile with { Correction = profile.Correction with { Enabled = false } };
        Assert.Equal(-4, new EqualizerResponse(off, 48000).PreampDb(), 5);
        var wide = profile with { WidthPercent = 150 };
        Assert.Equal(-7 - 20 * Math.Log10(1.5), new EqualizerResponse(wide, 48000).PreampDb(), 5);
    }

    [Theory]
    [InlineData(0, .5, .5)]
    [InlineData(100, 1, 0)]
    [InlineData(150, 1.25, -.25)]
    public void WidthPreservesTheMidChannel(int width, double left, double right)
    {
        var processor = new MixerProcessor(48000, 2);
        processor.Configure(new() { WidthPercent = width, AutoPreamp = false });
        processor.Reset();
        float[] samples = [1, 0, .3f, .3f];
        processor.Process(samples);
        Assert.Equal(left, samples[0], 5);
        Assert.Equal(right, samples[1], 5);
        Assert.Equal(.3f, samples[2]);
        Assert.Equal(.3f, samples[3]);
    }

    [Fact]
    public void CrossfeedHasMemoryPreservesMonoAndResetsAfterSeek()
    {
        var processor = new MixerProcessor(48000, 2);
        processor.Configure(new() { Crossfeed = CrossfeedLevel.Natural });
        processor.Reset();
        float[] impulse = [1, 0, 0, 0];
        processor.Process(impulse);
        Assert.InRange(impulse[1], .001f, .1f);
        Assert.InRange(impulse[3], .001f, impulse[1]);
        Assert.Equal(1, impulse[0] + impulse[1], 5);
        processor.Reset();
        float[] centered = [.25f, .25f, 0, 0];
        processor.Process(centered);
        Assert.Equal([.25f, .25f, 0, 0], centered);
    }

    [Fact]
    public void NeutralIsBitExactAndChangesFadeAcrossBlockBoundaries()
    {
        var processor = new MixerProcessor(48000, 2);
        float[] original = [.75f, -.25f, .12f, -.05f];
        var samples = original.ToArray();
        processor.Process(samples);
        Assert.Equal(original, samples);
        processor.Configure(new() { WidthPercent = 0 });
        var block = Enumerable.Range(0, 480).Select(i => i % 2 == 0 ? 1f : 0f).ToArray();
        processor.Process(block);
        Assert.InRange(block[0], .99f, 1f);
        Assert.Equal(.75, block[^2], 5);
        for (var i = 0; i < block.Length; i++) block[i] = i % 2 == 0 ? 1 : 0;
        processor.Process(block);
        Assert.Equal(.5f, block[^2]);
    }

    [Fact]
    public void AutoEqImportsOnlyEnabledFiltersAndStaysOutsideTrackSettings()
    {
        var correction = AutoEqImport.Parse("Example", """
            # AutoEq
            Preamp: -4.5 dB
            Filter 1: ON LSC Fc 105 Hz Gain 4.0 dB Q 0.71
            Filter 2: OFF PK Fc 1000 Hz Gain 0 dB Q 1
            Filter 3: ON PK Fc 2450 Hz Gain -2.5 dB Q 3.4
            Filter 4: ON HSC Fc 8500 Hz Gain +1.0 dB Q 0.7
            """);
        Assert.Equal(-4.5, correction.PreampDb);
        Assert.Equal([EqFilter.LowShelf, EqFilter.Peak, EqFilter.HighShelf], correction.Bands.Select(b => b.Filter));
        var profile = new DecodeProfile { Parametric = true, Bands = correction.Bands, Correction = correction };
        var restored = JsonSerializer.Deserialize<DecodeProfile>(JsonSerializer.Serialize(profile))!;
        Assert.Null(restored.Correction);
        Assert.True(restored.Parametric);
        Assert.True(restored.Bands.SequenceEqual(profile.Bands));
        var prefs = new DecodePreferences();
        prefs = prefs with { Corrections = prefs.Corrections.Add("bass/Wasapi/A", correction) };
        var outputs = JsonSerializer.Deserialize<DecodePreferences>(JsonSerializer.Serialize(prefs))!.Corrections;
        Assert.True(outputs["bass/Wasapi/A"].Bands.SequenceEqual(correction.Bands));
        Assert.False(outputs.ContainsKey("bass/Wasapi/B"));
    }

    [Theory]
    [InlineData("Preamp: 0 dB")]
    [InlineData("Filter 1: ON PK Fc 40 Hz Gain 4 dB Q 0")]
    [InlineData("Filter 1: ON PK Fc 40 Hz Gain 4 dB Q 1\nFilter 2: ON UNKNOWN")]
    [InlineData("Filter 1: ON PK Fc 40 Hz Gain 90 dB Q 1")]
    public void ImportRejectsInvalidOrIncompleteCorrections(string input) =>
        Assert.Throws<FormatException>(() => AutoEqImport.Parse("Example", input));
}
