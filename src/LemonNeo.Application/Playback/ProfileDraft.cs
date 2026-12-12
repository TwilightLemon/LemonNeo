using System.Collections.Immutable;
using LemonNeo.Core.Library;
using LemonNeo.Core.Playback;

namespace LemonNeo.Application.Playback;

/// <summary>A null override explicitly restores inheritance. Missing keys retain the stored value.</summary>
public sealed record ProfileDraft
{
    public static ProfileDraft Empty { get; } = new();
    public bool? EffectsEnabled { get; init; }
    public ImmutableDictionary<string, HeadphoneCorrection>? Corrections { get; init; }
    public DecodeProfile? Global { get; init; }
    public ImmutableDictionary<(Guid Playlist, Guid? Item), DecodeProfile?> Overrides { get; init; } =
        ImmutableDictionary<(Guid, Guid?), DecodeProfile?>.Empty;

    public ProfileDraft WithProfile(Guid? playlist, Guid? item, DecodeProfile? value) =>
        playlist is { } id
            ? this with { Overrides = Overrides.SetItem((id, item), value?.Normalize()) }
            : this with { Global = value?.Normalize() ?? new() };

    public DecodeProfile? GetOverride(Playlist playlist, PlaylistItem? item = null) =>
        Overrides.TryGetValue((playlist.Id, item?.Id), out var value)
            ? value : item is null ? playlist.DecodeProfile : item.DecodeProfile;

    // Bypass only the playback path. Editors still resolve the untouched scoped
    // settings, including unsaved changes and device-specific corrections.
    public ResolvedDecodeProfile ResolvePlayback(DecodePreferences preferences, Playlist? playlist, PlaylistItem? item,
        string outputKey)
    {
        if (!(EffectsEnabled ?? preferences.EffectsEnabled)) return ResolvedDecodeProfile.Bypassed;
        var resolved = Resolve(preferences.Global, playlist, item);
        var correction = (Corrections ?? preferences.Corrections).GetValueOrDefault(outputKey);
        return resolved with { Profile = resolved.Profile with { Correction = correction } };
    }

    public ResolvedDecodeProfile Resolve(DecodeProfile global, Playlist? playlist, PlaylistItem? item)
    {
        if (playlist is not null)
        {
            if (item is not null && GetOverride(playlist, item) is { } song)
                return new(song.Normalize(), playlist.Id, item.Id);
            if (GetOverride(playlist) is { } list) return new(list.Normalize(), playlist.Id);
        }
        return new((Global ?? global).Normalize());
    }
}
