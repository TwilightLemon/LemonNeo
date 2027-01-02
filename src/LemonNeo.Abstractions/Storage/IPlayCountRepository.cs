using LemonNeo.Core.Music;

namespace LemonNeo.Abstractions.Storage;

public interface IPlayCountRepository
{
    Task<Dictionary<MusicItemId, int>> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(IReadOnlyDictionary<MusicItemId, int> counts, CancellationToken cancellationToken = default);
}
