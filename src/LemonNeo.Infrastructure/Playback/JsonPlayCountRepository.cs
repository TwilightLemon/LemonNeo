using System.Text.Json;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Core.Music;

namespace LemonNeo.Infrastructure.Playback;

internal sealed class JsonPlayCountRepository(string dataDirectory) : IPlayCountRepository
{
    private sealed record PlayCountEntry(string ProviderId, string RemoteId, int Count);

    private readonly string _path = Path.Combine(dataDirectory, "play-counts.json");

    public async Task<Dictionary<MusicItemId, int>> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var stream = File.OpenRead(_path);
            var entries = await JsonSerializer.DeserializeAsync<PlayCountEntry[]>(stream,
                JsonSerializerOptions.Web, cancellationToken) ?? throw new JsonException("Empty play count data.");
            var counts = new Dictionary<MusicItemId, int>(entries.Length);
            foreach (var entry in entries)
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.ProviderId) ||
                    string.IsNullOrWhiteSpace(entry.RemoteId) || entry.Count < 1 ||
                    !counts.TryAdd(new(entry.ProviderId, entry.RemoteId), entry.Count))
                    throw new JsonException("Invalid or duplicate play count entry.");
            }
            return counts;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        catch (JsonException)
        {
            // Preview builds discard incompatible counts. I/O failures still reach the caller.
            var empty = new Dictionary<MusicItemId, int>();
            await SaveAsync(empty, cancellationToken);
            return empty;
        }
    }

    public async Task SaveAsync(IReadOnlyDictionary<MusicItemId, int> counts,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(dataDirectory);
        var temporary = _path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                await JsonSerializer.SerializeAsync(stream, counts.Select(pair =>
                    new PlayCountEntry(pair.Key.ProviderId, pair.Key.RemoteId, pair.Value)),
                    JsonSerializerOptions.Web, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _path, overwrite: true);
        }
        catch
        {
            // Preserve the original save or cancellation error if cleanup also fails.
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
