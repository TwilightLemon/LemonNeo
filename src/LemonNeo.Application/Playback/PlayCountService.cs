using System.Collections.Immutable;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Application.Playback;

/// <summary>Local plays belong to the queued track, independent of online reporting and login.</summary>
public sealed class PlayCountService(IPlayCountRepository repository, ILogger<PlayCountService>? logger = null)
{
    private volatile ImmutableDictionary<MusicItemId, int> _counts = ImmutableDictionary<MusicItemId, int>.Empty;
    private readonly object _saveGate = new();
    private Task? _pendingSave;
    private bool _loaded;
    private volatile bool _saveFailed;
    private volatile bool _loadFailed;

    public IReadOnlyDictionary<MusicItemId, int> Counts => _counts;
    public bool StorageError => _loadFailed || _saveFailed;
    public event EventHandler? Changed;

    internal async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (_loaded || _loadFailed) return;
        try
        {
            _counts = (await repository.LoadAsync(cancellationToken)).ToImmutableDictionary();
            _loaded = true;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Keep counting in memory, but never overwrite a file we could not read.
            _loadFailed = true;
            logger?.LogWarning(error, "Could not load local play counts.");
        }
    }

    // Readers only see immutable snapshots. No disk I/O or callbacks under either lock.
    internal void Record(MusicItemId id)
    {
        lock (_saveGate)
        {
            var count = _counts.GetValueOrDefault(id);
            if (count == int.MaxValue) return;
            _counts = _counts.SetItem(id, count + 1);
            _pendingSave ??= Task.Run(SavePendingAsync);
        }
    }

    private async Task SavePendingAsync()
    {
        while (true)
        {
            var snapshot = _counts;
            NotifyChanged();
            if (_loaded) await SaveAsync(snapshot);
            lock (_saveGate)
            {
                // Each snapshot is cumulative. Only the newest one needs another write.
                if (!ReferenceEquals(snapshot, _counts)) continue;
                _pendingSave = null;
                return;
            }
        }
    }

    private void NotifyChanged()
    {
        if (Changed is not { } handlers) return;
        foreach (EventHandler handler in handlers.GetInvocationList())
            try { handler(this, EventArgs.Empty); }
            catch (Exception error) { logger?.LogWarning(error, "A play count subscriber failed."); }
    }

    private async Task SaveAsync(IReadOnlyDictionary<MusicItemId, int> snapshot)
    {
        var failed = _saveFailed;
        try
        {
            await repository.SaveAsync(snapshot);
            _saveFailed = false;
        }
        catch (Exception error)
        {
            _saveFailed = true;
            logger?.LogWarning(error, "Could not persist local play counts.");
        }
        if (failed != _saveFailed) NotifyChanged();
    }

    internal async Task DrainAsync()
    {
        Task? pending;
        lock (_saveGate) pending = _pendingSave;
        if (pending is not null) await pending;
        if (_saveFailed) await SaveAsync(_counts);
    }
}
