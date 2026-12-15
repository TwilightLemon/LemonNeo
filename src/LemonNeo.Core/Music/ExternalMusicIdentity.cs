using System.Text.Json.Serialization;

namespace LemonNeo.Core.Music;

/// <summary>Identifiers reported together for one recording in one catalogue.</summary>
public sealed class ExternalMusicIdentity : IEquatable<ExternalMusicIdentity>
{
    public IReadOnlyList<ExternalMusicId> Ids { get; }
    [JsonIgnore] public string Namespace => Ids[0].Namespace;

    public ExternalMusicIdentity(IReadOnlyList<ExternalMusicId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0 || ids.Any(id => string.IsNullOrWhiteSpace(id.Namespace) ||
                !string.Equals(id.Namespace, ids[0].Namespace, StringComparison.OrdinalIgnoreCase)) ||
            ids.Select(id => id.Kind).Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Count)
            throw new ArgumentException("An identity needs one namespace and at most one value per ID kind.", nameof(ids));
        Ids = Array.AsReadOnly(ids.ToArray());
    }

    public string? GetValue(string? kind) =>
        Ids.FirstOrDefault(id => string.Equals(id.Kind, kind, StringComparison.OrdinalIgnoreCase))?.Value;

    public bool IsSubsetOf(ExternalMusicIdentity other) =>
        Namespace.Equals(other.Namespace, StringComparison.OrdinalIgnoreCase) &&
        Ids.All(id => other.GetValue(id.Kind) == id.Value);

    public bool Equals(ExternalMusicIdentity? other) =>
        other is not null && Ids.Count == other.Ids.Count && IsSubsetOf(other);

    public override bool Equals(object? obj) => obj is ExternalMusicIdentity other && Equals(other);

    public override int GetHashCode()
    {
        var hash = StringComparer.OrdinalIgnoreCase.GetHashCode(Namespace);
        foreach (var id in Ids)
            hash ^= HashCode.Combine(id.Kind?.ToUpperInvariant(), id.Value);
        return hash;
    }

    // Flat imports have no pairing information. Never zip or cross-join ambiguous values.
    public static ExternalMusicIdentity[] FromFlat(IEnumerable<ExternalMusicId> ids)
    {
        var result = new List<ExternalMusicIdentity>();
        foreach (var group in ids.DistinctBy(MusicCacheIdentity.Normalize)
                     .GroupBy(id => id.Namespace, StringComparer.OrdinalIgnoreCase))
        {
            if (group.GroupBy(id => id.Kind, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                result.AddRange(group.Select(id => new ExternalMusicIdentity([id])));
            else
                result.Add(new ExternalMusicIdentity(group.ToArray()));
        }
        return result.ToArray();
    }

    // Only attach newly discovered sibling IDs to an unambiguous existing recording.
    public static IReadOnlyList<ExternalMusicIdentity> Enrich(
        IReadOnlyList<ExternalMusicIdentity> original, IEnumerable<ExternalMusicId> additions)
    {
        var groups = original.ToList();
        foreach (var ns in FromFlat(additions).GroupBy(g => g.Namespace, StringComparer.OrdinalIgnoreCase))
        {
            var matches = original.Where(g => g.Namespace.Equals(ns.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0) groups.AddRange(ns);
            else if (matches.Length == 1 && ns.Count() == 1)
            {
                var incoming = ns.Single();
                if (incoming.Ids.All(id => matches[0].GetValue(id.Kind) is null))
                    groups[groups.IndexOf(matches[0])] = new ExternalMusicIdentity([.. matches[0].Ids, .. incoming.Ids]);
            }
        }
        return groups;
    }
}
