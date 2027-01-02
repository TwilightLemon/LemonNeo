using System.Collections.Concurrent;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Application.Playback;

/// <summary>Consent is bound to one login. Playback methods run under the session lock.</summary>
public sealed class ListeningHistory
{
    private sealed class Login(IListeningHistoryProvider provider, string userId)
    {
        internal readonly IListeningHistoryProvider Provider = provider;
        internal readonly string PlaybackId = provider.PlaybackProviderId;
        internal readonly string UserId = userId;
        internal readonly CancellationTokenSource Lifetime = new();
        internal int Warned;
    }

    private readonly ConcurrentDictionary<string, Login> _enabled = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Task> _pending = [];
    private Login? _login;
    private ExternalMusicIdentity? _recording;
    private TimeSpan _startedAt;

    internal ListeningHistory() { }

    public event Action<string>? ReportFailed;

    // Called by the host on sign-in, sign-out and preference changes, including same-user re-login.
    public void Configure(IListeningHistoryProvider provider, string? enabledUserId)
    {
        if (_enabled.TryRemove(provider.Id, out var old)) old.Lifetime.Cancel();
        if (!string.IsNullOrWhiteSpace(enabledUserId) &&
            provider.State is { IsAuthenticated: true } state && state.UserId == enabledUserId)
            _enabled[provider.Id] = new Login(provider, enabledUserId);
    }

    internal void Start(PlaybackSourceDetails source, TimeSpan elapsed = default)
    {
        if (source is not { IsCached: false, Source: HttpPlaybackSource, ProviderId: { } id, Identity: { } recording } ||
            !_enabled.TryGetValue(recording.Namespace, out var login) ||
            !string.Equals(login.PlaybackId, id, StringComparison.OrdinalIgnoreCase) ||
            !recording.Ids.Contains(source.SourceId)) return;

        _login = login;
        _recording = recording;
        _startedAt = elapsed;
    }

    // A change of recording ends the previous account's interval without restarting the local play.
    internal void Switch(PlaybackSourceDetails previous, PlaybackSourceDetails next, TimeSpan? duration, TimeSpan elapsed)
    {
        if (previous.ProviderId != next.ProviderId || previous.IsCached != next.IsCached ||
            previous.SourceId != next.SourceId || !Equals(previous.Identity, next.Identity))
        {
            End(elapsed, duration, completed: false);
            Start(next, elapsed);
        }
    }

    internal void End(TimeSpan elapsed, TimeSpan? duration, bool completed)
    {
        if (_login is not { } login) return;
        _login = null;
        var played = elapsed - _startedAt;
        _pending.RemoveAll(task => task.IsCompleted);
        if (played < TimeSpan.FromSeconds(1) || login.Lifetime.IsCancellationRequested || _pending.Count >= 4) return;

        var record = new ListeningRecord(_recording!, played, duration, completed);
        _pending.Add(Task.Run(async () =>
        {
            var token = login.Lifetime.Token;
            try
            {
                if (!token.IsCancellationRequested && login.Provider.State is { IsAuthenticated: true } state &&
                    state.UserId == login.UserId)
                    await login.Provider.ReportListeningAsync(login.UserId, record, token);
            }
            catch (Exception)
            {
                if (!token.IsCancellationRequested && Interlocked.Exchange(ref login.Warned, 1) == 0)
                    ReportFailed?.Invoke(login.Provider.Descriptor.Name);
            }
        }));
    }

    internal async Task DrainAsync()
    {
        try { await Task.WhenAll(_pending).WaitAsync(TimeSpan.FromSeconds(1)); }
        catch (TimeoutException) { }
        foreach (var login in _enabled.Values) login.Lifetime.Cancel();
        _enabled.Clear();
    }
}
