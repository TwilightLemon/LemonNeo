using System.Collections.Concurrent;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Application.Playback;

/// <summary>Consent is bound to one login. Playback notifications are delivered in order.</summary>
public sealed class ListeningHistory
{
    private sealed class Login(IListeningHistoryProvider provider, string userId, long revision)
    {
        internal readonly IListeningHistoryProvider Provider = provider;
        internal readonly string PlaybackId = provider.PlaybackProviderId;
        internal readonly string UserId = userId;
        internal readonly long Revision = revision;
        internal readonly CancellationTokenSource Lifetime = new();
        internal int Warned;
    }

    private sealed record Interval(Login Login, ExternalMusicIdentity Recording, TimeSpan StartedAt);

    private readonly ConcurrentDictionary<string, Login> _enabled = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Task> _pending = [];
    private readonly PlaybackSessionService _session;
    private Interval? _interval;
    private PlaybackSourceDetails? _source;

    public ListeningHistory(PlaybackSessionService session)
    {
        _session = session;
        session.MetadataChanged += OnMetadata;
        session.PlaybackEnded += OnEnded;
    }

    public event Action<string>? ReportFailed;

    // Called by the host on sign-in, sign-out and preference changes, including same-user re-login.
    public void Configure(IListeningHistoryProvider provider, string? enabledUserId)
    {
        if (_enabled.TryRemove(provider.Id, out var old)) old.Lifetime.Cancel();
        if (!string.IsNullOrWhiteSpace(enabledUserId) &&
            provider.State is { IsAuthenticated: true } state && state.UserId == enabledUserId)
            _enabled[provider.Id] = new Login(provider, enabledUserId, _session.Snapshot.Revision);
    }

    private void OnMetadata(object? sender, PlaybackSessionChangedEventArgs args)
    {
        var snapshot = args.Snapshot;
        if (snapshot.State is not (PlaybackState.Playing or PlaybackState.Paused) ||
            snapshot.SourceDetails is not { } source) return;
        var previous = _source;
        if (previous is not null && SameRecording(previous, source)) return;

        // A different recording closes only the remote interval. Local plays span quality switches.
        if (previous is not null) End(snapshot.Timeline.Played, snapshot.Timeline.Duration, false);
        _source = source;
        if (source is not { IsCached: false, Source: HttpPlaybackSource, ProviderId: { } id, Identity: { } recording } ||
            !_enabled.TryGetValue(recording.Namespace, out var login) || snapshot.Revision <= login.Revision ||
            !string.Equals(login.PlaybackId, id, StringComparison.OrdinalIgnoreCase) ||
            !recording.Ids.Contains(source.SourceId)) return;

        _interval = new(login, recording, previous is null ? TimeSpan.Zero : snapshot.Timeline.Played);
    }

    private static bool SameRecording(PlaybackSourceDetails previous, PlaybackSourceDetails current)
    {
        if (!string.Equals(previous.ProviderId, current.ProviderId, StringComparison.OrdinalIgnoreCase) ||
            previous.IsCached != current.IsCached || previous.Source.GetType() != current.Source.GetType()) return false;
        // A later quality lookup may have filled in a sibling identifier.
        if (previous.Identity is { } left && current.Identity is { } right)
            return left.IsSubsetOf(right) || right.IsSubsetOf(left);
        return previous.SourceId == current.SourceId && previous.Identity == current.Identity;
    }

    private void OnEnded(object? sender, PlaybackEndedEventArgs args)
    {
        _source = null;
        End(args.Snapshot.Timeline.Played, args.Snapshot.Timeline.Duration, args.Completed);
    }

    private void End(TimeSpan elapsed, TimeSpan? duration, bool completed)
    {
        if (_interval is not { } interval) return;
        _interval = null;
        var login = interval.Login;
        var played = elapsed - interval.StartedAt;
        _pending.RemoveAll(task => task.IsCompleted);
        if (played < TimeSpan.FromSeconds(1) || login.Lifetime.IsCancellationRequested || _pending.Count >= 4) return;

        var record = new ListeningRecord(interval.Recording, played, duration, completed);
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

    public async Task DrainAsync()
    {
        try { await Task.WhenAll(_pending).WaitAsync(TimeSpan.FromSeconds(1)); }
        catch (TimeoutException) { }
        foreach (var login in _enabled.Values) login.Lifetime.Cancel();
        _enabled.Clear();
    }
}
