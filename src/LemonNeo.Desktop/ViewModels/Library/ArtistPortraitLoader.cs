using LemonNeo.Application.Providers;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Desktop.ViewModels.Library;

/// <summary>One visible batch per chart. Superseded requests share the same concurrency limit until they exit.</summary>
internal sealed class ArtistPortraitLoader(ArtistResolver artists, ILogger logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _slots = new(3, 3);
    private readonly List<Task> _pending = [];
    private CancellationTokenSource? _current;
    private IReadOnlyDictionary<HomeRankingRow, Task>? _requests;
    private Task? _disposeTask;

    public Task LoadAsync(IEnumerable<HomeRankingRow> rows)
    {
        ObjectDisposedException.ThrowIf(_disposeTask is not null, this);
        Cancel();
        _pending.RemoveAll(task => task.IsCompleted);
        var batch = _current = new CancellationTokenSource();
        var load = LoadPageAsync(rows, batch);
        if (!load.IsCompleted) _pending.Add(load);
        return load;
    }

    public void Cancel() => _current?.Cancel();

    public Task WaitForAsync(HomeRankingRow row, CancellationToken cancellationToken) =>
        _requests?.GetValueOrDefault(row)?.WaitAsync(cancellationToken) ?? Task.CompletedTask;

    private async Task LoadPageAsync(IEnumerable<HomeRankingRow> rows, CancellationTokenSource batch)
    {
        try
        {
            _requests = rows.ToDictionary(row => row, row => LoadRowAsync(row, batch.Token));
            await Task.WhenAll(_requests.Values);
        }
        finally
        {
            if (ReferenceEquals(batch, _current))
            {
                _current = null;
                _requests = null;
            }
            batch.Dispose();
        }
    }

    private async Task LoadRowAsync(HomeRankingRow row, CancellationToken token)
    {
        if (row.Artist is not null || !row.IsArtist) return;
        try
        {
            await _slots.WaitAsync(token);
            try
            {
                var artist = await artists.ResolveArtistAsync(row.Name, row.ArtistTracks, token);
                if (!token.IsCancellationRequested && artist is not null) row.SetArtist(artist);
            }
            finally { _slots.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogWarning(error, "Could not load artist portrait");
        }
    }

    public ValueTask DisposeAsync() => new(_disposeTask ??= DisposeCoreAsync());

    private async Task DisposeCoreAsync()
    {
        Cancel();
        await Task.WhenAll(_pending);
        _pending.Clear();
        _slots.Dispose();
    }
}
