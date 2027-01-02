using System.Text.Json;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Core.Music;

namespace LemonNeo.Infrastructure.Playback;

internal sealed class JsonPlayCountRepository(string dataDirectory) : IPlayCountRepository
{
    private readonly string _path = Path.Combine(dataDirectory, "play-counts.json");

    public async Task<Dictionary<MusicItemId, int>> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var stream = File.OpenRead(_path);
            var raw = await JsonSerializer.DeserializeAsync<Dictionary<string, int>>(stream,
                cancellationToken: cancellationToken) ?? throw new JsonException("Empty play count data.");
            var counts = new Dictionary<MusicItemId, int>(raw.Count);
            foreach (var (key, count) in raw)
            {
                var separator = key.IndexOf(':');
                if (separator < 1 || separator == key.Length - 1 || count < 0)
                    throw new JsonException("Invalid play count entry.");
                if (count > 0) counts[new(key[..separator], key[(separator + 1)..])] = count;
            }
            return counts;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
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
                await JsonSerializer.SerializeAsync(stream, counts.ToDictionary(x => x.Key.ToString(), x => x.Value),
                    cancellationToken: cancellationToken);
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
