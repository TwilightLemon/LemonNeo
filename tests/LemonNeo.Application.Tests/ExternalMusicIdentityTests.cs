using System.Text.Json;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class ExternalMusicIdentityTests
{
    [Fact]
    public void LegacyJsonNeverGuessesPairsAndWritesOnlyStructuredGroups()
    {
        const string legacy = """
            {"id":{"providerId":"local","remoteId":"one"},"title":"Song","externalIds":[
              {"namespace":"qqmusic","kind":"song-mid","value":"Q"},
              {"namespace":"qqmusic","kind":"song-id","value":"1"},
              {"namespace":"kugou","kind":"audio-hash","value":"A"},
              {"namespace":"kugou","kind":"song-id","value":"2"},
              {"namespace":"kugou","kind":"audio-hash","value":"B"},
              {"namespace":"kugou","kind":"song-id","value":"3"}
            ]}
            """;
        var track = JsonSerializer.Deserialize<Track>(legacy, JsonSerializerOptions.Web)!;
        Assert.Equal(5, track.ExternalIdentities.Count);
        Assert.Equal("Q", track.ExternalIdentities[0].GetValue("song-mid"));
        Assert.All(track.ExternalIdentities.Skip(1), group => Assert.Single(group.Ids));
        var json = JsonSerializer.Serialize(track, JsonSerializerOptions.Web);
        Assert.DoesNotContain("externalIds", json);
        var restored = JsonSerializer.Deserialize<Track>(json, JsonSerializerOptions.Web)!;
        Assert.Equal(track.ExternalIdentities, restored.ExternalIdentities);
        Assert.Equal(track.ExternalIds, restored.ExternalIds);
    }

    [Fact]
    public void SharedHashesSurviveSerializationAsIndependentRecordings()
    {
        var track = new Track
        {
            Id = new("local", "song"), Title = "Song",
            ExternalIdentities =
            [
                new([new("kugou", "shared", "audio-hash"), new("kugou", "1", "song-id")]),
                new([new("kugou", "shared", "audio-hash"), new("kugou", "2", "song-id")])
            ]
        };
        var saved = JsonSerializer.Deserialize<Track>(JsonSerializer.Serialize(track))!;
        Assert.Equal(track.ExternalIdentities, saved.ExternalIdentities);
        Assert.Equal(2, saved.ExternalIdentities.Count);
        Assert.Equal(4, saved.ExternalIds.Count);
    }

    [Fact]
    public void GroupEqualityIgnoresOrderAndSchemeCaseButIncludesEveryValue()
    {
        var first = new ExternalMusicIdentity([new("qqmusic", "A", "song-mid"), new("qqmusic", "1", "song-id")]);
        var same = new ExternalMusicIdentity([new("QQMusic", "1", "song-id"), new("QQMusic", "A", "SONG-MID")]);
        var other = new ExternalMusicIdentity([new("qqmusic", "a", "song-mid"), new("qqmusic", "1", "song-id")]);
        Assert.Equal(first, same);
        Assert.Equal(first.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(first, other);
        Assert.Throws<ArgumentException>(() => new ExternalMusicIdentity([first.Ids[0], other.Ids[0]]));
        Assert.Throws<ArgumentException>(() => new ExternalMusicIdentity([first.Ids[0], new("netease", "1", "song-id")]));
    }
}
