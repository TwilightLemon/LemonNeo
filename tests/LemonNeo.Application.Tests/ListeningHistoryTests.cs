using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class ListeningHistoryTests
{
    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(double seconds) => _ticks += Seconds(seconds).Ticks;
    }

    // A history-only account has no discovery or radio capabilities.
    private sealed class Provider(string id) : IListeningHistoryProvider
    {
        public string Id => id;
        public string PlaybackProviderId => id + "-playback";
        public ProviderDescriptor Descriptor => new(id, id);
        public AuthenticationState State { get; set; } = new(true, "User", "42");
        public readonly List<ListeningRecord> Records = [];
        public Func<CancellationToken, Task>? Send;
        public Task ReportListeningAsync(string userId, ListeningRecord record, CancellationToken token)
        {
            lock (Records) Records.Add(record);
            return Send?.Invoke(token) ?? Task.CompletedTask;
        }

        public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<AuthenticationState> AuthenticateAsync(AuthenticationRequest request, CancellationToken token) => throw new NotSupportedException();
        public Task SignOutAsync(CancellationToken token) => throw new NotSupportedException();
    }

    private static TimeSpan Seconds(double value) => TimeSpan.FromSeconds(value);
    private static PlaybackSourceDetails Source(string id = "qqmusic")
    {
        var song = new ExternalMusicId(id, "123", "song-id");
        return new(new HttpPlaybackSource { Uri = new("https://example.test") }, id + "-playback", song, false)
            { Identity = new([song]) };
    }

    private readonly Clock _clock = new();
    private readonly Provider _provider = new("qqmusic");
    private readonly ListeningHistory _history;

    public ListeningHistoryTests()
    {
        _history = new ListeningHistory(_clock);
        _history.Configure(_provider, "42");
    }

    [Fact]
    public async Task OnlyElapsedPlaybackCountsRegardlessOfCursorDistance()
    {
        _history.Start(Source(), Seconds(10));
        _clock.Advance(3);
        _history.Sample(Seconds(16), true);
        _clock.Advance(30); // stalled
        _history.BeginSeek(Seconds(16));
        _clock.Advance(5);
        _history.Sample(Seconds(41), true);
        _history.EndSeek(Seconds(41), true);
        _clock.Advance(4);
        _history.Sample(Seconds(43), false);
        _clock.Advance(90); // paused
        _history.Sample(Seconds(43), true);
        _clock.Advance(1);
        _history.Sample(Seconds(44), false);
        _history.End(Seconds(44.1));
        await _history.DrainAsync();
        var report = Assert.Single(_provider.Records);
        Assert.Equal(Seconds(8), report.Played);
        Assert.False(report.Completed);
    }

    [Fact]
    public async Task SameRecordingSurvivesQualitySwitchAndGaplessEndOnlyReportsOnce()
    {
        _history.Start(Source(), Seconds(0));
        _clock.Advance(2);
        _history.Switch(Source(), Source(), Seconds(120), Seconds(2), Seconds(2), true);
        _clock.Advance(3);
        _history.End(null, completed: true);
        _history.End(null);
        await _history.DrainAsync();
        var report = Assert.Single(_provider.Records);
        Assert.Equal(Seconds(5), report.Played);
        Assert.True(report.Completed);
    }

    [Fact]
    public async Task SourceSwitchReportsEachPartToItsOwnAccount()
    {
        var other = new Provider("kugou");
        _history.Configure(other, "42");
        _history.Start(Source(), Seconds(0));
        _clock.Advance(2);
        _history.Switch(Source(), Source("kugou"), Seconds(60), Seconds(2), Seconds(2), true);
        _clock.Advance(4);
        _history.End(Seconds(60), completed: true);
        await _history.DrainAsync();
        Assert.Equal(Seconds(2), Assert.Single(_provider.Records).Played);
        Assert.Equal(Seconds(4), Assert.Single(other.Records).Played);
    }

    [Fact]
    public async Task UnknownLocalCachedShortAndMismatchedSourcesAreIgnored()
    {
        var source = Source();
        foreach (var value in new[] { source with { ProviderId = null }, source with { IsCached = true },
                     source with { Source = new FilePlaybackSource("file.flac") },
                     source with { ProviderId = "alternative" }, source with { Identity = Source("other").Identity } })
        {
            _history.Start(value, TimeSpan.Zero);
            _clock.Advance(3);
            _history.End(null, true);
        }
        _history.Start(source, TimeSpan.Zero);
        _clock.Advance(.9);
        _history.End(null, true);
        await _history.DrainAsync();
        Assert.Empty(_provider.Records);
    }

    [Fact]
    public async Task ConsentOnlyCoversNewPlaybackInOneLogin()
    {
        _history.Configure(_provider, null);
        _history.Start(Source(), TimeSpan.Zero);
        _history.Configure(_provider, "42");
        _clock.Advance(3);
        _history.End(null, true);
        _history.Start(Source(), TimeSpan.Zero);
        _clock.Advance(3);
        _history.Configure(_provider, "42");
        _history.End(null, true);
        _history.Start(Source(), TimeSpan.Zero);
        _clock.Advance(3);
        _provider.State = new(true, "Other", "43");
        _history.End(null, true);
        await _history.DrainAsync();
        Assert.Empty(_provider.Records);
    }

    [Fact]
    public async Task DisablingCancelsInFlightReport()
    {
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        _provider.Send = token =>
        {
            entered.SetResult(token);
            return Task.Delay(Timeout.Infinite, token);
        };
        _history.Start(Source(), TimeSpan.Zero);
        _clock.Advance(2);
        _history.End(null, true);
        var token = await entered.Task.WaitAsync(Seconds(5));
        _history.Configure(_provider, null);
        Assert.True(token.IsCancellationRequested);
        await _history.DrainAsync();
    }
}
