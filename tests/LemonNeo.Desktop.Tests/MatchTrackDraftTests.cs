using LemonNeo.Application.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Metadata;
using Xunit;

namespace LemonNeo.Desktop.Tests;

public sealed class MatchTrackDraftTests
{
    private static MetadataMatch Candidate(string ns, string title, double confidence) =>
        new(ns, ns, new Track
        {
            Id = new(ns, title), Title = title, ExternalIds = [new(ns, title, "id")],
            Album = new() { Title = title, Id = new(ns, "album") }
        }, confidence, "");

    [Fact]
    public void EditorAddsASecondRecordingEvenWhenTheHashIsShared()
    {
        using var text = new LocalizationService();
        static ExternalMusicIdentity Group(string song) =>
            new([new("kugou", "hash", "audio-hash"), new("kugou", song, "song-id")]);
        var track = new Track { Id = new("local", "a"), Title = "Song", ExternalIdentities = [Group("1")] };
        var editor = new TrackEditorViewModel(track, text);
        Assert.Equal(1, editor.AddExternalIdentities([Group("1"), Group("2")]));
        Assert.Equal([Group("1"), Group("2")], editor.Build().ExternalIdentities);
        editor.RemoveExternalIdentityCommand.Execute(editor.ExternalIdentities[0]);
        Assert.Equal(Group("2"), Assert.Single(editor.Build().ExternalIdentities));
        Assert.Equal(Group("1"), Assert.Single(track.ExternalIdentities));
    }

    [Fact]
    public void ReviewKeepsLowScoringChoicesAndManualEditsUntilReset()
    {
        using var text = new LocalizationService();
        var original = new Track { Id = new("local", "a"), Title = "Original", ExternalIds = [new("file", "path")] };
        var draft = new MatchTrackDraft(Guid.NewGuid(), original, text, null, () => { });
        draft.SetResults(["netease", "qqmusic"], new MetadataLookupResult(
            [Candidate("netease", "Low", .63), Candidate("qqmusic", "QQ", .79), Candidate("netease", "High", .81)],
            new Dictionary<string, string>()));
        var ne = draft.Platforms[0];
        var qq = draft.Platforms[1];
        Assert.Equal(3, ne.Choices.Length);
        Assert.False(qq.Selection.HasTrack);
        Assert.Equal("High", ne.Selection.Match?.Track.Title);
        Assert.True(draft.Included);
        Assert.Equal("High", draft.Build().Album?.Title);
        Assert.Equal("High", draft.Fields[0].Value);
        Assert.True(draft.HasAlbumIdChange);

        draft.Fields[0].Value = "Custom";
        draft.AddedIds.Single().Value = "123";
        qq.Selection = qq.Choices[1];
        Assert.Equal(["path", "123", "QQ"], draft.Build().ExternalIds.Select(id => id.Value));
        ne.Selection = ne.Choices[2];
        Assert.Equal("High", draft.Build().Album?.Title);
        draft.Metadata!.Selection = draft.Metadata.Choices[2];
        var edited = draft.Build();
        Assert.Equal("QQ", edited.Album?.Title);
        Assert.Equal("Custom", edited.Title);
        Assert.True(draft.Included);
        Assert.Equal(["path", "Low", "QQ"], edited.ExternalIds.Select(id => id.Value));
        draft.Fields[2].Value = "New album";
        Assert.False(draft.HasAlbumIdChange);
        Assert.Null(draft.Build().Album?.Id);
        draft.ResetCommand.Execute(null);
        Assert.Equal("High", draft.Build().Title);
        Assert.Equal(["path", "High"], draft.Build().ExternalIds.Select(id => id.Value));
        Assert.Equal("High", draft.Build().Album?.Title);
        Assert.Null(original.Album);
        Assert.Single(original.ExternalIds);
    }

    [Theory]
    [InlineData(.79)]
    [InlineData(.80)]
    public void MetadataAlwaysRecommendedButIdsAtOrBelowThresholdRequireManualSelection(double confidence)
    {
        using var text = new LocalizationService();
        var original = new Track { Id = new("local", "a"), Title = "Filename", Duration = TimeSpan.FromTicks(123456789) };
        var weak = Candidate("qqmusic", "Best", confidence);
        weak = weak with { Track = weak.Track with { Duration = TimeSpan.FromSeconds(99) } };
        var draft = new MatchTrackDraft(Guid.NewGuid(), original, text, null, () => { });
        draft.SetResults(["qqmusic"], new([Candidate("qqmusic", "Other", .55), weak], new Dictionary<string, string>()));
        Assert.Same(weak, draft.Metadata!.Selection.Match);
        var platform = draft.Platforms.Single();
        Assert.False(platform.Selection.HasTrack);
        Assert.True(draft.Included);
        Assert.Empty(draft.AddedIds);
        platform.Selection = platform.Choices[1];
        Assert.Equal("Best", Assert.Single(draft.Build().ExternalIds).Value);
        draft.Fields[3].Value = "99";
        Assert.Equal(original.Duration, draft.Build().Duration);
        Assert.Equal("Best", draft.Build().Title);
        var editor = new TrackEditorViewModel(original, text);
        editor.ApplyMetadata(weak.Track);
        Assert.Equal(original.Duration, editor.Build().Duration);
    }

    [Fact]
    public void ReviewUsesOnlyRequestedMissingPlatformsAndKeepsMetadataWithoutIds()
    {
        using var text = new LocalizationService();
        var original = new Track { Id = new("local", "a"), Title = "File", ExternalIds = [new("qqmusic", "keep")] };
        var draft = new MatchTrackDraft(Guid.NewGuid(), original, text, null, () => { });
        var top = Candidate("kugou", "Best metadata", .99);
        top = top with { Track = top.Track with { ExternalIds = [] } };
        draft.SetResults(["qqmusic", "kugou", "netease"], new([
            Candidate("other", "Unrequested", 1), Candidate("qqmusic", "Linked", 1),
            Candidate("netease", "Second", .91), top, Candidate("kugou", "Hash", .801)
        ], new Dictionary<string, string>()));
        Assert.Same(top, draft.Metadata!.Selection.Match);
        Assert.Equal(4, draft.Metadata.Choices.Length);
        Assert.False(draft.Platforms[0].HasChoices);
        Assert.Equal(["keep", "Hash", "Second"], draft.Build().ExternalIds.Select(id => id.Value));
        draft.Included = false;
        draft.Platforms[1].Selection = draft.Platforms[1].Choices[0];
        Assert.False(draft.Included);
        Assert.Equal("Best metadata", draft.Build().Title);
        Assert.Equal(["keep", "Second"], draft.Build().ExternalIds.Select(id => id.Value));
    }

    [Fact]
    public void IgnoringACandidateRemovesItsChangesAndKeepsExistingIds()
    {
        using var text = new LocalizationService();
        var original = new Track { Id = new("local", "a"), Title = "Original", ExternalIds = [new("qqmusic", "keep")] };
        var draft = new MatchTrackDraft(Guid.NewGuid(), original, text, null, () => { });
        draft.SetResults(["netease", "qqmusic"], new MetadataLookupResult(
            [Candidate("netease", "New", .93)], new Dictionary<string, string>()));
        Assert.True(draft.HasChanges);
        Assert.False(draft.Platforms[1].HasChoices);
        draft.Metadata!.Selection = draft.Metadata.Choices[0];
        Assert.Equal(original.Title, draft.Build().Title);
        Assert.Equal(["keep", "New"], draft.Build().ExternalIds.Select(id => id.Value));
        draft.Platforms[0].Selection = draft.Platforms[0].Choices[0];
        Assert.False(draft.HasChanges);
        Assert.Equal(original.ExternalIds, draft.Build().ExternalIds);
        draft.Fields[3].Value = "-5";
        Assert.True(draft.Fields[3].IsReadOnly);
        Assert.Null(draft.Build().Duration);
    }
}
