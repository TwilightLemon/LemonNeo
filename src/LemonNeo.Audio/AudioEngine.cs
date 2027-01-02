using System.Diagnostics;
using System.Net;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Microsoft.Extensions.Logging;
using Un4seen.Bass;
using Un4seen.Bass.AddOn.Fx;
using BassApi = Un4seen.Bass.Bass;

namespace LemonNeo.Audio;

public sealed partial class AudioEngine(ILogger<AudioEngine> logger, IWebProxy networkProxy) : IAsyncDisposable
{
    public const string Name = "BASS";
    public bool IsAvailable { get; private set; }
    public string? InitializationError { get; private set; }
    public AudioOutputConfiguration OutputConfiguration { get; private set; } = new();
    public IReadOnlyList<AudioOutputBackend> OutputBackends { get; } = BassOutput.SupportsDeviceSelection
        ? Array.AsReadOnly(Enum.GetValues<AudioOutputBackend>()) : [];

    public IReadOnlyList<AudioOutputDevice> GetOutputDevices(AudioOutputBackend backend) =>
        IsAvailable && OutputBackends.Contains(backend) ? BassOutput.GetDevices(backend) : [];

    private const int FftBinCountValue = 2048;
    private const int InvalidStream = 0;
    private readonly float[] _fftData = new float[FftBinCountValue];
    private long _fftTimestamp;
    private readonly object _gate = new();
    private readonly ILogger<AudioEngine> _logger = logger;
    private int _device;
    private const BASSFlag StreamFlags = BASSFlag.BASS_SAMPLE_FLOAT | BASSFlag.BASS_STREAM_DECODE;
    private bool _disposed;
    private readonly Dictionary<int, PlaybackStream> _streams = [];
    private readonly List<Task<PlaybackStream>> _preparations = [];
    private readonly List<Task> _encodings = [];
    private int _flacPlugin;
    private int _stream;
    private BassOutput? _output;
    private float _volume = 1;
    private Task? _pendingPause;
    private int _fadeRevision;

    public void Initialize(AudioOutputConfiguration configuration)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (IsAvailable) return;
            OutputConfiguration = BassOutput.SupportsDeviceSelection
                ? AudioOutputConfiguration.Normalize(configuration) : new();
            try
            {
                InitializeNative();
                IsAvailable = true;
                InitializationError = null;
            }
            catch (Exception exception)
            {
                InitializationError = exception.GetBaseException().Message;
                _logger.LogError(exception, "Could not initialize the built-in audio engine.");
            }
        }
    }

    private void InitializeNative()
    {
        BassRuntime.EnsureLoaded();
        BassNet.Registration("lemon.app@qq.com", "2X52325160022");
        // Every platform opens decode-only sources. The output session owns the real device.
        if (!BassApi.BASS_Init(0, 44100, BASSInit.BASS_DEVICE_DEFAULT, IntPtr.Zero))
            throw BassFailure("initialize audio decoding");
        _device = BassApi.BASS_GetDevice();

        try
        {
            var flacPath = BassRuntime.LibraryPath("bassflac");
            _flacPlugin = BassApi.BASS_PluginLoad(flacPath);
            if (_flacPlugin == 0) throw BassFailure($"load the FLAC decoder '{flacPath}'");
        }
        catch
        {
            BassApi.BASS_SetDevice(_device);
            BassApi.BASS_Free();
            throw;
        }
    }

    // An encoder can outlive its playback stream while draining the final download blocks.
    internal bool TryBeginEncoding(Task lifetime)
    {
        lock (_gate)
        {
            if (!IsAvailable || _disposed || !BassApi.BASS_SetDevice(_device)) return false;
            _encodings.RemoveAll(task => task.IsCompleted);
            _encodings.Add(lifetime);
            return true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task[] preparations;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (!IsAvailable) return;
            IsAvailable = false;
            preparations = _preparations.ToArray();
        }
        try { await Task.WhenAll(preparations); }
        catch (Exception) { /* Each preparation owns and releases its failed resources. */ }
        int[] streams;
        lock (_gate) streams = _streams.Keys.ToArray();
        foreach (var stream in streams) ReleaseStream(stream);
        // Free streams first so aborted downloads wake any waiting encoders.
        await Task.WhenAll(_encodings);
        lock (_gate)
        {
            if (_flacPlugin != 0)
            {
                BassApi.BASS_PluginFree(_flacPlugin);
                _flacPlugin = 0;
            }

            BassApi.BASS_SetDevice(_device);
            BassApi.BASS_Free();
            State = PlayerState.Stopped;
        }
    }

    private PlayerState State { get; set; } = PlayerState.Stopped;

    private PlayerTimeline ReadTimeline(TimeSpan? fallbackDuration)
    {
        _output!.ReportBufferHealth(_logger);
        var position = ChannelTime(_output.GetPosition(out var consumed)) ?? TimeSpan.Zero;
        var duration = ChannelTime(BassApi.BASS_ChannelGetLength(_stream)) ?? fallbackDuration;
        var hasEnded = State == PlayerState.Playing && _output.HasEnded();
        return new PlayerTimeline(position, duration, hasEnded, hasEnded ? _output.FinalOutputTime : consumed);
    }

    private bool TryGetFftData(Span<float> destination)
    {
        if (destination.Length < FftBinCountValue || State != PlayerState.Playing) return false;
        // The playback bar, mixer and background can request the same frame.
        if (_fftTimestamp == 0 || Stopwatch.GetElapsedTime(_fftTimestamp).TotalMilliseconds >= 12)
        {
            const int flags = (int)(BASSData.BASS_DATA_FFT4096 | BASSData.BASS_DATA_FFT_REMOVEDC);
            var read = _output!.ReadFft(_fftData, flags);
            if (read <= 0) return false;
            _fftTimestamp = Stopwatch.GetTimestamp();
        }
        _fftData.AsSpan().CopyTo(destination);
        return true;
    }

    private async Task SeekAsync(PlaybackStream expected, TimeSpan position, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (position < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(position));
        int stream;
        long bytes;
        bool resumeAfterSeeking;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!ReferenceEquals(_streams.GetValueOrDefault(_stream), expected)) return;
            stream = _stream;
            var duration = ChannelTime(BassApi.BASS_ChannelGetLength(_stream));
            if (duration is { } length && position > length) position = length;
            bytes = BassApi.BASS_ChannelSeconds2Bytes(stream, position.TotalSeconds);
            if (bytes < 0) throw BassFailure("convert the playback position", BassApi.BASS_ErrorGetCode());

            resumeAfterSeeking = State == PlayerState.Playing;
            if (resumeAfterSeeking || _pendingPause is not null) PauseOutput(flush: true);

            // Leave an untouched successor and its prefetched PCM in the queue. If the
            // device already buffered its first frames, flush and rewind it before
            // restarting. A failed rewind leaves it detached for the session to replace.
            if (_output!.MixedSuccessor is { } handle)
            {
                var next = _streams[handle];
                if (next.Unqueue(keepCurrent: true, reuse: true))
                {
                    try { expected.QueueNext(next); }
                    catch (Exception error) { _logger.LogWarning(error, "Could not requeue audio during seek."); }
                }
            }
        }

        var wait = Stopwatch.StartNew();
        var waitingForDownload = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                ThrowIfDisposed();
                if (!ReferenceEquals(_streams.GetValueOrDefault(_stream), expected))
                    throw new InvalidOperationException(
                        "The audio stream changed while restoring the playback position.");

                if (_output!.Seek(bytes))
                {
                    _streams[stream].ResetMixer();
                    if (resumeAfterSeeking && State == PlayerState.Paused) ResumeOutput();
                    return;
                }

                // Capture the failing call's error before querying download state:
                // subsequent BASS calls overwrite the thread-local error code.
                var error = BassApi.BASS_ErrorGetCode();
                var source = _streams[stream].Source;
                var connected = expected.IsHttp &&
                                BassApi.BASS_StreamGetFilePosition(source,
                                    BASSStreamFilePosition.BASS_FILEPOS_CONNECTED) > 0;
                var blocked = expected.IsHttp &&
                              (BassApi.BASS_ChannelGetInfo(source)?.flags & BASSFlag.BASS_STREAM_BLOCK) != 0;
                // A reported BASS_OK alongside a failed network seek is not
                // grounds to lose the restore attempt while data is arriving.
                if (!connected || blocked || error is not (BASSError.BASS_ERROR_POSITION or BASSError.BASS_OK))
                    throw BassFailure("restore the playback position", error);

                if (wait.Elapsed >= TimeSpan.FromSeconds(30))
                    throw new InvalidOperationException(
                        $"Timed out waiting for audio to buffer at {position:c}. The saved playback position is retained; try resume again.");

                if (!waitingForDownload)
                {
                    waitingForDownload = true;
                    _logger.LogInformation("Buffering audio to restore playback at {Position}.", position);
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }
    }

    /// <summary>Opens a request-owned stream without starting playback or locking the active stream during I/O.</summary>
    public Task<PlaybackStream> PrepareAsync(Track track, PlaybackSource source,
        IPlaybackDownloadSink? downloadSink = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!IsAvailable) throw new InvalidOperationException(InitializationError ?? "Audio is not initialized.");
            _preparations.RemoveAll(task => task.IsCompleted);
            var task = Task.Run(() => PrepareCore(track, source, downloadSink, cancellationToken), CancellationToken.None);
            _preparations.Add(task);
            return task;
        }
    }

    private PlaybackStream PrepareCore(Track track, PlaybackSource source, IPlaybackDownloadSink? sink,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!BassApi.BASS_SetDevice(_device))
            throw new PlaybackResolutionException("Could not select the audio device.", BassFailure("select the audio device"));
        var forwarder = sink is null ? null : new BassDownloadForwarder(sink);
        var stream = InvalidStream;
        try
        {
            // BASS_StreamCreateURL may block in native I/O. No active-player lock is held,
            // and the returned handle belongs exclusively to this request.
            stream = source switch
            {
                FilePlaybackSource file => CreateFileStream(file),
                HttpPlaybackSource { IsDirectAudio: true } http => CreateHttpStream(http, forwarder),
                _ => throw new NotSupportedException($"BASS Player does not support '{source.GetType().Name}'.")
            };
            if (stream == InvalidStream) throw BassFailure("open the audio stream");
            token.ThrowIfCancellationRequested();
            var decodedSource = stream;
            forwarder?.SetStream(decodedSource);
            const BASSFlag flags = BASSFlag.BASS_FX_FREESOURCE | StreamFlags;
            var tempo = BassFx.BASS_FX_TempoCreate(decodedSource, flags);
            if (tempo == 0)
                throw new PlaybackResolutionException("Could not initialize the tempo stream.", BassFailure("create the tempo stream"));
            stream = tempo; // Freeing this handle also releases the original download/decoder.
            lock (_gate)
            {
                ThrowIfDisposed();
                var prepared = new PlaybackStream(this, track, stream, decodedSource, source is HttpPlaybackSource, forwarder);
                _streams.Add(stream, prepared);
                return prepared;
            }
        }
        catch
        {
            if (stream != InvalidStream) BassApi.BASS_StreamFree(stream);
            GC.KeepAlive(forwarder);
            forwarder?.Dispose();
            throw;
        }
    }

    private int CreateFileStream(FilePlaybackSource source)
    {
        var path = Path.GetFullPath(source.Path);
        if (!File.Exists(path)) throw new FileNotFoundException("The local audio file no longer exists.", path);

        return BassApi.BASS_StreamCreateFile(path, 0, 0, StreamFlags);
    }

    private int CreateHttpStream(HttpPlaybackSource source, BassDownloadForwarder? forwarder)
    {
        var headers = source.Headers.Select(header =>
        {
            if (header.Key.IndexOfAny(['\r', '\n']) >= 0 || header.Value.IndexOfAny(['\r', '\n']) >= 0)
                throw new ArgumentException("HTTP playback headers cannot contain line breaks.");

            return $"{header.Key}: {header.Value}";
        }).ToArray();
        // Keep the callback rooted before BASS begins receiving bytes, which
        // may happen before StreamCreateURL returns. Terminate every header.
        var downloadHeaders = source.Headers.Keys.Contains("Accept-Encoding", StringComparer.OrdinalIgnoreCase)
            ? headers
            : [.. headers, "Accept-Encoding: identity"];
        var sourceWithHeaders = string.Join("\r\n", new[] { source.Uri.ToString() }.Concat(downloadHeaders)) + "\r\n";
        ApplyNetworkProxy(source.Uri);
        var stream = BassApi.BASS_StreamCreateURL(
            sourceWithHeaders,
            0,
            StreamFlags,
            forwarder?.DownloadCallback,
            IntPtr.Zero);
        if (stream == InvalidStream)
        {
            var error = BassApi.BASS_ErrorGetCode();
            throw BassFailure("open the network audio stream", error);
        }

        return stream;
    }

    /// <summary>BASS performs its own downloads, so mirror the host proxy into its native configuration.</summary>
    private void ApplyNetworkProxy(Uri destination)
    {
        var value = "";
        var proxy = networkProxy;
        if (!proxy.IsBypassed(destination))
        {
            var address = proxy.GetProxy(destination);
            if (address is not null && !address.Equals(destination))
            {
                var builder = new UriBuilder(address);
                if (builder.UserName.Length == 0 &&
                    proxy.Credentials?.GetCredential(address, "Basic") is { } credentials)
                {
                    builder.UserName = credentials.UserName;
                    builder.Password = credentials.Password;
                }

                value = builder.Uri.GetLeftPart(UriPartial.Authority);
            }
        }

        if (!BassApi.BASS_SetConfigString(BASSConfig.BASS_CONFIG_NET_PROXY, value))
            _logger.LogWarning("Could not apply the network proxy to the BASS stream.");
    }

    private void ReleaseStream(int stream, PlaybackStream? expected = null)
    {
        BassDownloadForwarder? forwarder;
        PlaybackStream? owned;
        lock (_gate)
        {
            if (!_streams.TryGetValue(stream, out owned) || expected is not null && !ReferenceEquals(owned, expected)) return;
            if (_output?.IsQueued(stream) == true && !_output.TryUnqueue()) StopOutput();
            _streams.Remove(stream);
            forwarder = owned.Forwarder;
            if (_stream == stream) StopOutput();
        }
        BassApi.BASS_StreamFree(stream);
        GC.KeepAlive(owned);
        GC.KeepAlive(forwarder);
        forwarder?.Dispose();
    }

    public void ChangeOutput(AudioOutputConfiguration next)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!IsAvailable || !OutputBackends.Contains(next.Backend))
                throw new NotSupportedException("The requested audio output is unavailable.");
            next = AudioOutputConfiguration.Normalize(next);
            var previous = OutputConfiguration;
            if (previous == next) return;
            ReopenOutput(next, previous);
            OutputConfiguration = next;
        }
    }

    private void ReopenOutput(AudioOutputConfiguration next, AudioOutputConfiguration previous)
    {
        if (_output is { } old)
        {
            var playing = State == PlayerState.Playing;
            if (playing || _pendingPause is not null) old.Pause(flush: true);
            _pendingPause = null;
            var position = old.GetPosition(out _);
            old.Dispose();
            _output = null;
            _fftTimestamp = 0;
            // Seekable streams resume at the audible position. Live streams continue at the decoding head.
            void RestorePosition()
            {
                if (position >= 0 && BassApi.BASS_ChannelSetPosition(_stream, position))
                    _streams[_stream].ResetMixer();
            }
            RestorePosition();
            try
            {
                _output = BassOutput.Start(_stream, _device, next, playing);
            }
            catch (Exception failure)
            {
                try
                {
                    // A failed device start may already have prefetched PCM.
                    RestorePosition();
                    _output = BassOutput.Start(_stream, _device, previous, playing);
                }
                catch (Exception restore)
                {
                    StopOutput();
                    throw new AggregateException("Could not switch or restore the audio output.", failure, restore);
                }
                throw;
            }
        }
    }

    private Task BeginFadeOut()
    {
        if (_pendingPause is not null) return _pendingPause;
        if (State != PlayerState.Playing) return Task.CompletedTask;
        var delay = _volume == 0 ? 0 : _output!.FadeOut();
        if (delay <= 0)
        {
            PauseOutput();
            return Task.CompletedTask;
        }

        // Expose the requested state immediately so another toggle reverses the
        // fade. Do not hold the player lock while the native output drains.
        State = PlayerState.Paused;
        return _pendingPause = FinishPauseAsync(delay, ++_fadeRevision);
    }

    private async Task FinishPauseAsync(int delay, int revision)
    {
        await Task.Delay(delay).ConfigureAwait(false);
        lock (_gate)
        {
            if (revision != _fadeRevision || _pendingPause is null) return;
            try { PauseOutput(); }
            catch
            {
                State = PlayerState.Playing;
                _output!.SetFadeIn(false);
                throw;
            }
        }
    }

    private void PauseOutput(bool flush = false)
    {
        _pendingPause = null;
        _output!.Pause(flush);
        State = PlayerState.Paused;
    }

    private void ResumeOutput(bool fadeIn = false)
    {
        _fftTimestamp = 0;
        var reverse = _pendingPause is not null;
        _pendingPause = null;
        if (reverse) _output!.SetFadeIn(fadeIn, reverse: true);
        else _output!.Play(fadeIn);
        State = PlayerState.Playing;
    }

    private void StopOutput()
    {
        _pendingPause = null;
        _fftTimestamp = 0;
        _output?.Dispose();
        _output = null;
        _stream = InvalidStream;
        State = PlayerState.Stopped;
    }

    internal static InvalidOperationException BassFailure(string operation)
    {
        return new InvalidOperationException($"BASS could not {operation}. Error: {BassApi.BASS_ErrorGetCode()}.");
    }

    private static InvalidOperationException BassFailure(string operation, BASSError error)
    {
        return error == BASSError.BASS_OK
            ? new InvalidOperationException(
                $"BASS could not {operation}. The native call failed without an error code.")
            : new InvalidOperationException($"BASS could not {operation}. Error: {error}.");
    }

    private TimeSpan? ChannelTime(long bytePosition)
    {
        if (bytePosition < 0) return null;

        var seconds = BassApi.BASS_ChannelBytes2Seconds(_stream, bytePosition);
        return double.IsFinite(seconds) && seconds >= 0 && seconds <= TimeSpan.MaxValue.TotalSeconds
            ? TimeSpan.FromSeconds(seconds)
            : null;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
