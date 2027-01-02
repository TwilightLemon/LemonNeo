using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Un4seen.Bass;
using BassApi = Un4seen.Bass.Bass;

namespace LemonNeo.Audio;

/// <summary>
/// Keeps decoding and managed DSP off the WASAPI/ASIO device thread. Only the
/// producer touches the decoder during playback. BASSmix reads a native FIFO.
/// Control operations are serialized by AudioEngine, never by the device thread.
/// </summary>
internal sealed class BassPcmBuffer : IDisposable
{
    private const int TargetMilliseconds = 150;
    private const int BlockMilliseconds = 10;
    private readonly int _source;
    private readonly int _bytesPerSecond;
    private readonly float[] _pcm;
    private readonly ManualResetEventSlim _stop = new(false, 0);
    private readonly ManualResetEventSlim _ready = new();
    private Thread? _worker;
    private bool _finished;
    private Exception? _failure;
    private int _lowWaterEvents, _emptyEvents, _longestReadMs, _longestRefillMs;

    // The tempo channel reports original media bytes, whereas the push stream
    // counts output bytes. Keep recent boundaries so even a live tempo change
    // only affects the clock when its samples actually reach the listener.
    private readonly (long Output, long Media)[] _positions = new (long, long)[256];
    private int _last;
    private int _count = 1;

    public int Channel { get; }

    public BassPcmBuffer(int source, int rate, int channels)
    {
        _source = source;
        _bytesPerSecond = checked(rate * channels * sizeof(float));
        _pcm = new float[Math.Max(1, rate * BlockMilliseconds / 1000) * channels];
        _positions[0] = (0, Math.Max(0, BassApi.BASS_ChannelGetPosition(source)));
        Channel = BassApi.BASS_StreamCreate(rate, channels, BASSFlag.BASS_SAMPLE_FLOAT | BASSFlag.BASS_STREAM_DECODE,
            BASSStreamProc.STREAMPROC_PUSH);
        if (Channel == 0) throw AudioEngine.BassFailure("create the PCM queue");
    }

    public void Start()
    {
        if (_worker is not null || _finished) return;
        _stop.Reset();
        _ready.Reset();
        var worker = new Thread(Produce)
        {
            Name = "Lemon Neo PCM producer", IsBackground = true, Priority = ThreadPriority.AboveNormal
        };
        worker.Start();
        _worker = worker;
        // Never hold player/session locks indefinitely waiting for a slow decoder.
        if (_ready.Wait(50) && _failure is { } error)
            throw new InvalidOperationException("Could not prebuffer audio.", error);
    }

    public void Pause()
    {
        if (_worker is null) return;
        _stop.Set();
        _worker.Join();
        _worker = null;
    }

    public bool Seek(long position, int mixer)
    {
        // The device and producer are stopped. Preserve the native seek error
        // for the caller's HTTP buffering/retry logic.
        if (!BassApi.BASS_ChannelSetPosition(_source, position, BASSMode.BASS_POS_BYTE)) return false;
        if (!BassQueueMixer.Seek(mixer, Channel, 0))
            throw AudioEngine.BassFailure("flush queued PCM after seeking");
        _positions[0] = (0, position);
        _last = 0;
        _count = 1;
        _finished = false;
        _failure = null;
        return true;
    }

    public TimeSpan OutputTime(long output) => TimeSpan.FromSeconds((double)output / _bytesPerSecond);

    // Only use after the mixer has confirmed EOF or promoted its successor.
    public TimeSpan FinalOutputTime
    {
        get { lock (_positions) return OutputTime(_positions[_last].Output); }
    }

    public long MediaPosition(long output)
    {
        lock (_positions)
        {
            var next = _positions[_last];
            if (output >= next.Output) return next.Media;
            for (var i = 1; i < _count; i++)
            {
                var point = _positions[(_last + _positions.Length - i) % _positions.Length];
                if (output >= point.Output)
                    return point.Media + (output - point.Output) * (next.Media - point.Media) / (next.Output - point.Output);
                next = point;
            }
            return next.Media;
        }
    }

    private void Produce()
    {
        try
        {
            var target = (long)_bytesPerSecond * TargetMilliseconds / 1000;
            var low = false;
            var empty = false;
            long lastWrite = 0;
            while (!_stop.IsSet)
            {
                var queued = BassApi.BASS_StreamPutData(Channel, IntPtr.Zero, 0);
                if (queued < 0) throw AudioEngine.BassFailure("measure the PCM queue");
                if (queued >= target)
                {
                    _ready.Set();
                    low = empty = false;
                    if (_stop.Wait(BlockMilliseconds)) break;
                    continue;
                }
                if (_ready.IsSet)
                {
                    if (!low && queued < target / 5)
                    {
                        Interlocked.Increment(ref _lowWaterEvents);
                        low = true;
                    }
                    if (!empty && queued == 0)
                    {
                        Interlocked.Increment(ref _emptyEvents);
                        empty = true;
                    }
                }
                var start = Stopwatch.GetTimestamp();
                var read = BassApi.BASS_ChannelGetData(_source, _pcm, _pcm.Length * sizeof(float));
                var elapsed = (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (elapsed > _longestReadMs) Interlocked.Exchange(ref _longestReadMs, elapsed);
                if (read <= 0)
                {
                    if (read < 0 && BassApi.BASS_ErrorGetCode() != BASSError.BASS_ERROR_ENDED)
                        throw AudioEngine.BassFailure("decode PCM");
                    if (read < 0 || BassApi.BASS_ChannelIsActive(_source) == BASSActive.BASS_ACTIVE_STOPPED)
                    {
                        Finish();
                        return;
                    }
                    // A network stall is not EOF. Let the device start even
                    // when there is no initial data, and retry without spinning.
                    _ready.Set();
                    if (_stop.Wait(BlockMilliseconds)) break;
                    continue;
                }
                var media = BassApi.BASS_ChannelGetPosition(_source);
                lock (_positions)
                {
                    var last = _positions[_last];
                    _last = (_last + 1) % _positions.Length;
                    _positions[_last] = (last.Output + read, media < 0 ? last.Media + read : media);
                    if (_count < _positions.Length) _count++;
                }
                var remaining = BassApi.BASS_StreamPutData(Channel, _pcm, read);
                if (remaining < 0)
                    throw AudioEngine.BassFailure("queue decoded PCM");
                var now = Stopwatch.GetTimestamp();
                if (lastWrite != 0)
                {
                    var gap = (int)Stopwatch.GetElapsedTime(lastWrite, now).TotalMilliseconds;
                    if (gap > _longestRefillMs) Interlocked.Exchange(ref _longestRefillMs, gap);
                }
                lastWrite = now;
                // A long read/GC can exhaust the FIFO after the check above.
                if (_ready.IsSet && !empty && remaining == read)
                {
                    Interlocked.Increment(ref _emptyEvents);
                    empty = true;
                }
            }
        }
        catch (Exception error)
        {
            _failure = error;
            Finish();
        }
        finally { _ready.Set(); }
    }

    private void Finish()
    {
        _finished = true;
        BassApi.BASS_StreamPutData(Channel, IntPtr.Zero, (int)BASSStreamProc.BASS_STREAMPROC_END);
    }

    // Called by the player monitor. Never log or invoke subscribers from Produce.
    public void Report(ILogger logger)
    {
        var low = Interlocked.Exchange(ref _lowWaterEvents, 0);
        var empty = Interlocked.Exchange(ref _emptyEvents, 0);
        var longest = Interlocked.Exchange(ref _longestReadMs, 0);
        var gap = Interlocked.Exchange(ref _longestRefillMs, 0);
        if (low > 0 || empty > 0 || Math.Max(longest, gap) >= TargetMilliseconds / 2)
            logger.LogWarning("PCM buffer below 30 ms: {Low}, empty: {Empty}, longest decode: {Duration} ms, longest refill interval: {Interval} ms.",
                low, empty, longest, gap);
        if (Interlocked.Exchange(ref _failure, null) is { } failure)
            logger.LogError(failure, "Audio producer stopped.");
    }

    public void Dispose()
    {
        Pause();
        BassApi.BASS_StreamFree(Channel);
        _ready.Dispose();
        _stop.Dispose();
    }
}
