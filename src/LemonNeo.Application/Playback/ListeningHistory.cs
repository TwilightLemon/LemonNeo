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
    private readonly TimeProvider _clock;
    private Login? _login;
    private ExternalMusicIdentity? _recording;
    private TimeSpan _played;
    private TimeSpan _position;
    private long _sample;
    private bool _playing;
    private int _seeks;
    internal bool IsTracking => _login is not null;

    internal ListeningHistory(TimeProvider clock) => _clock = clock;

    public event Action<string>? ReportFailed;

    // Called by the host on sign-in, sign-out and preference changes, including same-user re-login.
    public void Configure(IListeningHistoryProvider provider, string? enabledUserId)
    {
        if (_enabled.TryRemove(provider.Id, out var old)) old.Lifetime.Cancel();
        if (!string.IsNullOrWhiteSpace(enabledUserId) &&
            provider.State is { IsAuthenticated: true } state && state.UserId == enabledUserId)
            _enabled[provider.Id] = new Login(provider, enabledUserId);
    }

    internal void Start(PlaybackSourceDetails source, TimeSpan position, bool playing = true)
    {
        if (source is not { IsCached: false, Source: HttpPlaybackSource, ProviderId: { } id, Identity: { } recording } ||
            !_enabled.TryGetValue(recording.Namespace, out var login) ||
            !string.Equals(login.PlaybackId, id, StringComparison.OrdinalIgnoreCase) ||
            !recording.Ids.Contains(source.SourceId)) return;

        _login = login;
        _recording = recording;
        _played = TimeSpan.Zero;
        _seeks = 0;
        Reset(position, playing);
    }

    internal void BeginSeek(TimeSpan position)
    {
        if (!IsTracking) return;
        Sample(position, false);
        _seeks++;
    }

    internal void EndSeek(TimeSpan position, bool playing)
    {
        if (_seeks > 0 && --_seeks == 0) Reset(position, playing);
    }

    internal void Switch(PlaybackSourceDetails previous, PlaybackSourceDetails next, TimeSpan? duration,
        TimeSpan position, TimeSpan start, bool playing)
    {
        Sample(position, false);
        if (previous.ProviderId != next.ProviderId || previous.IsCached != next.IsCached ||
            previous.SourceId != next.SourceId || !Equals(previous.Identity, next.Identity))
        {
            End(duration);
            Start(next, start, playing);
        }
        else
        {
            _seeks = 0;
            Reset(start, playing);
        }
    }

    private void Reset(TimeSpan position, bool playing)
    {
        _sample = _clock.GetTimestamp();
        _position = position;
        _playing = playing;
    }

    // The cursor only tells us whether audio moved. It never determines the amount of time credited.
    internal void Sample(TimeSpan position, bool playing)
    {
        if (_login is null || _seeks > 0) return;
        if (_playing && position > _position) _played += _clock.GetElapsedTime(_sample);
        Reset(position, playing);
    }

    internal void End(TimeSpan? duration, bool completed = false)
    {
        if (_login is not { } login) return;
        _login = null;
        // Gapless promotion confirms the last interval after the old cursor has been detached.
        if (completed && _playing) _played += _clock.GetElapsedTime(_sample);
        _pending.RemoveAll(task => task.IsCompleted);
        if (_played < TimeSpan.FromSeconds(1) || login.Lifetime.IsCancellationRequested || _pending.Count >= 4) return;

        var record = new ListeningRecord(_recording!, _played, duration, completed);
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
