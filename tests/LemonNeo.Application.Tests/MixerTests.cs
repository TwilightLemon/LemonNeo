using System.Collections.Immutable;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Library;
using LemonNeo.Core.Playback;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class MixerTests
{
    [Fact]
    public void PreviewResolvesAllScopesWithoutChangingStoredProfiles()
    {
        var global = new DecodeProfile();
        var song = new PlaylistItem
        {
            Track = new() { Id = new("local", "track"), Title = "Track" },
            SortKey = "1",
            DecodeProfile = new() { Speed = 1.25 }
        };
        var list = new Playlist { Name = "Test", Items = [song], DecodeProfile = new() { Speed = .8 } };
        var edited = new DecodeProfile { Speed = 1.5, Gains = DecodeProfile.Flat.SetItem(3, 6) };
        var draft = ProfileDraft.Empty.WithProfile(null, null, global with { Speed = 2 })
            .WithProfile(list.Id, null, edited);

        Assert.Equal(1.25, draft.Resolve(global, list, song).Profile.Speed);
        draft = draft.WithProfile(list.Id, song.Id, null);
        Assert.Equal(new ResolvedDecodeProfile(edited, list.Id), draft.Resolve(global, list, song));
        draft = draft.WithProfile(list.Id, null, null);
        Assert.Equal(new ResolvedDecodeProfile(global with { Speed = 2 }), draft.Resolve(global, list, song));
        draft = draft.WithProfile(list.Id, song.Id, edited);
        Assert.Equal(new ResolvedDecodeProfile(edited, list.Id, song.Id), draft.Resolve(global, list, song));

        Assert.Equal(1, global.Speed);
        Assert.Equal(.8, ProfileDraft.Empty.Resolve(global, list, null).Profile.Speed);
        Assert.Equal(1.25, ProfileDraft.Empty.Resolve(global, list, song).Profile.Speed);
    }

    [Fact]
    public void InvalidBandCountsResetAndGainsStayWithinLimits()
    {
        Assert.Equal(15, DecodeProfile.BandFrequencies.Length);
        Assert.Equal(DecodeProfile.Flat, new DecodeProfile { Gains = [1, 2, 3, 4, 5] }.Normalize().Gains);
        var gains = DecodeProfile.Flat.SetItem(0, double.NaN).SetItem(1, -20).SetItem(2, 15);
        var normalized = new DecodeProfile { Gains = gains }.Normalize();
        Assert.Equal([0d, -12, 12], normalized.Gains.Take(3));
    }

    [Theory]
    [InlineData(16000)]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void PeakingFiltersSumInDecibelsAndIgnoreBandsAtOrAboveNyquist(int rate)
    {
        var frequencies = DecodeProfile.BandFrequencies;
        var gains = frequencies.Select((_, i) => i % 2 == 0 ? 6d : -6d).ToImmutableArray();
        var combined = new EqualizerResponse(gains, rate);
        var sum = 0d;
        for (var i = 0; i < gains.Length; i++)
        {
            var filter = new EqualizerResponse(DecodeProfile.Flat.SetItem(i, gains[i]), rate);
            Assert.Equal(frequencies[i] < rate / 2 ? gains[i] : 0, filter.GainAt(frequencies[i]), 7);
            if (frequencies[i] >= rate / 2) Assert.Equal(0, filter.GainAt(5000));
            sum += filter.GainAt(1234);
        }
        Assert.Equal(sum, combined.GainAt(1234), 7);
        Assert.Equal(0, combined.GainAt(rate / 2d));
    }
}
