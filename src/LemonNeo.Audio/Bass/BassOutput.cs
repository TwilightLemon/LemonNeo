using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Un4seen.Bass;
using Un4seen.Bass.AddOn.Mix;
using Un4seen.BassAsio;
using Un4seen.BassWasapi;
using BassApi = Un4seen.Bass.Bass;

namespace LemonNeo.Audio;

/// <summary>One output device and mixer shared by consecutive tracks. Each stream owns its decoder.</summary>
internal sealed class BassOutput(AudioOutputBackend backend, int initialSource) : IDisposable
{
    private const BASSWASAPIDeviceInfo WasapiFilter = BASSWASAPIDeviceInfo.BASS_DEVICE_ENABLED |
                                                     BASSWASAPIDeviceInfo.BASS_DEVICE_INPUT |
                                                     BASSWASAPIDeviceInfo.BASS_DEVICE_LOOPBACK;
    private int? _device;
    private int _mixer;
    private int _source = initialSource;
    private BassPcmBuffer? _buffer;
    private int _queuedSource;
    private BassPcmBuffer? _queuedBuffer;
    private int QueuedInput => _queuedBuffer?.Channel ?? _queuedSource;
    private int MixerInput => _buffer?.Channel ?? _source;
    private int _rate;
    private int _channels;
    private int _wasapiDevice;
    private BASSWASAPIInit _wasapiFlags;
    private bool _wasapiNeedsFlush;
    private float _latency;
    private long? _pausedPosition;
    private TimeSpan? _pausedOutput;
    private long? _endedAt;

    public static bool SupportsDeviceSelection => OperatingSystem.IsWindows() &&
                                      RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.X86;

    public static IReadOnlyList<AudioOutputDevice> GetDevices(AudioOutputBackend backend)
    {
        return EnumerateDevices(backend).Select(device => device.Option).ToArray();
    }

    public static BassOutput Start(int source, int decodeDevice, AudioOutputConfiguration configuration,
        bool playing = true, bool fadeIn = false)
    {
        var output = new BassOutput(configuration.Backend, source);
        try
        {
            var info = BassApi.BASS_ChannelGetInfo(source)
                       ?? throw AudioEngine.BassFailure("read the decoded audio format");
            if (!BassApi.BASS_SetDevice(decodeDevice)) throw AudioEngine.BassFailure("select the decoding device");
            // Default BASS playback already has its own asynchronous playback buffer.
            // WASAPI and ASIO pull from a decode-only mixer on the device thread.
            if (configuration.Backend != AudioOutputBackend.Default)
            {
                output._buffer = new BassPcmBuffer(source, info.freq, info.chans);
                float volume = 1;
                if (!BassApi.BASS_ChannelGetAttribute(source, BASSAttribute.BASS_ATTRIB_VOL, ref volume))
                    throw AudioEngine.BassFailure("read the decoder volume");
                output.SetVolume(volume);
            }
            var device = configuration.DeviceId is null ? -1 : EnumerateDevices(configuration.Backend)
                .FirstOrDefault(device => string.Equals(device.Option.Id, configuration.DeviceId,
                    StringComparison.OrdinalIgnoreCase))?.Index
                ?? throw new InvalidOperationException($"The configured {configuration.Backend} output device is unavailable. Select an available device in Tools → Audio and output.");

            switch (configuration.Backend)
            {
                case AudioOutputBackend.Wasapi:
                    output.OpenWasapi(device, info, configuration);
                    break;
                case AudioOutputBackend.Asio:
                    output.OpenAsio(device, configuration.SampleRate);
                    break;
                default:
                    output.OpenDefault(device, configuration.SampleRate);
                    break;
            }

            if (playing) output.Play(fadeIn);
            else
            {
                if (configuration.Backend == AudioOutputBackend.Wasapi) output.InitializeWasapi();
                output._pausedPosition = BassApi.BASS_ChannelGetPosition(source);
            }
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    public void Play(bool fadeIn = false)
    {
        if (backend == AudioOutputBackend.Wasapi && _device is null) InitializeWasapi();
        SelectDevice();
        _buffer?.Start();
        _queuedBuffer?.Start();
        SetFadeIn(fadeIn);
        var started = backend switch
        {
            AudioOutputBackend.Wasapi => BassWasapi.BASS_WASAPI_Start(),
            AudioOutputBackend.Asio => BassAsio.BASS_ASIO_Start(0),
            _ => BassApi.BASS_ChannelPlay(_mixer, false)
        };
        if (!started)
        {
            var error = Failure("start playback");
            _buffer?.Pause();
            _queuedBuffer?.Pause();
            throw error;
        }
        _pausedPosition = null;
        _endedAt = null;
        if (backend == AudioOutputBackend.Asio)
            SetLatency(Math.Max(0, BassAsio.BASS_ASIO_GetLatency(false)) / (float)_rate);
    }

    public void SetFadeIn(bool enabled, bool reverse = false)
    {
        if (_buffer is null)
        {
            if (enabled) BassPlaybackFade.In(_mixer, 1, reverse);
            else BassPlaybackFade.Reset(_mixer, 1);
        }
        else if (!enabled || !BassPlaybackFade.EnvelopeFade(_mixer, MixerInput, true, reverse))
            BassPlaybackFade.ClearEnvelope(MixerInput);
    }

    public int FadeOut()
    {
        if (BassApi.BASS_ChannelIsActive(_mixer) != BASSActive.BASS_ACTIVE_PLAYING) return 0;
        if (_buffer is null) return BassPlaybackFade.Out(_mixer);
        UpdateWasapiLatency();
        if (!BassPlaybackFade.EnvelopeFade(_mixer, MixerInput, false)) return 0;
        // The device may already hold audio mixed before the ramp started.
        return BassPlaybackFade.OutMs + (int)Math.Ceiling(Math.Clamp(_latency, 0, .25f) * 1000);
    }

    public void Pause(bool flush)
    {
        var position = GetPosition(out _pausedOutput);
        SelectDevice();
        var paused = backend switch
        {
            AudioOutputBackend.Wasapi => BassWasapi.BASS_WASAPI_Stop(flush),
            AudioOutputBackend.Asio => BassAsio.BASS_ASIO_Stop(),
            // A seek can race the last device buffer before the monitor
            // publishes completion. A stopped mixer is already safe to seek.
            _ => BassApi.BASS_ChannelPause(_mixer) ||
                 BassApi.BASS_ErrorGetCode() == BASSError.BASS_ERROR_NOPLAY &&
                 BassApi.BASS_ChannelIsActive(_mixer) == BASSActive.BASS_ACTIVE_STOPPED
        };
        if (!paused) throw Failure("pause playback");
        _buffer?.Pause();
        _queuedBuffer?.Pause();
        _pausedPosition = position;
        _wasapiNeedsFlush = backend == AudioOutputBackend.Wasapi && !flush;
    }

    public bool Seek(long position)
    {
        if (!(_buffer?.Seek(position, _mixer) ?? BassQueueMixer.Seek(_mixer, _source, position))) return false;
        if (_wasapiNeedsFlush)
        {
            // A stopped WASAPI session cannot flush a buffer retained by Pause.
            // Reopen it on resume so the new position is the first audio played.
            SelectDevice();
            if (!BassWasapi.BASS_WASAPI_Free()) throw Failure("reset the WASAPI device after seeking");
            _device = null;
            _wasapiNeedsFlush = false;
        }
        if (backend == AudioOutputBackend.Wasapi) SetLatency(0);
        _pausedPosition = position;
        _pausedOutput = TimeSpan.Zero;
        _endedAt = null;
        return true;
    }

    public long GetPosition(out TimeSpan? consumed)
    {
        if (_pausedPosition is { } position)
        {
            consumed = _buffer is null ? null : _pausedOutput ?? TimeSpan.Zero;
            return position;
        }
        UpdateWasapiLatency();
        var output = BassMix.BASS_Mixer_ChannelGetPosition(MixerInput);
        consumed = output >= 0 ? _buffer?.OutputTime(output) : null;
        return output >= 0 && _buffer is not null ? _buffer.MediaPosition(output) : output;
    }

    public TimeSpan? FinalOutputTime => _buffer?.FinalOutputTime;

    public bool IsQueued(int source) => source != 0 && source == _queuedSource;

    // Only inspect this after pausing the device, so the queue cannot advance underneath us.
    public int? MixedSuccessor => _queuedSource != 0 && !BassQueueMixer.IsWaiting(QueuedInput)
        ? _queuedSource : null;

    public bool Queue(int source, int decodeDevice, float volume)
    {
        if (_queuedSource != 0 || source == _source || _endedAt is not null) return false;
        BassPcmBuffer? buffer = null;
        try
        {
            if (_buffer is not null)
            {
                if (!BassApi.BASS_SetDevice(decodeDevice)) throw AudioEngine.BassFailure("select the decoding device");
                var info = BassApi.BASS_ChannelGetInfo(source) ?? throw AudioEngine.BassFailure("read the next format");
                buffer = new BassPcmBuffer(source, info.freq, info.chans);
                buffer.Start();
                if (_pausedPosition is not null) buffer.Pause();
            }
            var input = buffer?.Channel ?? source;
            if (!BassApi.BASS_ChannelSetAttribute(input, BASSAttribute.BASS_ATTRIB_VOL, volume))
                throw AudioEngine.BassFailure("set the next volume");
            if (_pausedPosition is null && BassApi.BASS_ChannelIsActive(_mixer) == BASSActive.BASS_ACTIVE_STOPPED)
                return false;
            if (!BassQueueMixer.Add(_mixer, input)) throw AudioEngine.BassFailure("queue the next track");
            _queuedSource = source;
            _queuedBuffer = buffer;
            buffer = null;
            return true;
        }
        finally { buffer?.Dispose(); }
    }

    public bool TryPromote(int source, out long lastPosition, out TimeSpan? finalOutput)
    {
        lastPosition = 0;
        finalOutput = null;
        if (!IsQueued(source) || _pausedPosition is not null) return false;
        UpdateWasapiLatency();
        // The decoder can be several hundred ms ahead. Wait for the latency-adjusted
        // playback cursor, even if the mixer is already consuming the new input.
        if (!BassQueueMixer.HasReachedOutput(QueuedInput)) return false;
        lastPosition = GetPosition(out _);
        finalOutput = FinalOutputTime;
        var previous = _buffer;
        _source = source;
        _buffer = _queuedBuffer;
        _queuedSource = 0;
        _queuedBuffer = null;
        _endedAt = null;
        previous?.Dispose();
        return true;
    }

    // Once the next input has been mixed, removing it cannot recall buffered samples.
    // The caller must then flush the device and restore the current audible position.
    public bool TryUnqueue()
    {
        if (_queuedSource == 0) return true;
        if (!BassQueueMixer.TryRemove(_mixer, QueuedInput)) return false;
        _queuedSource = 0;
        _queuedBuffer?.Dispose();
        _queuedBuffer = null;
        return true;
    }

    public void ReportBufferHealth(ILogger logger) => _buffer?.Report(logger);

    public void SetVolume(float volume)
    {
        // Keep the decoder volume too. Opening another backend after promotion reads it back.
        if (_queuedSource != 0 && !BassApi.BASS_ChannelSetAttribute(_queuedSource, BASSAttribute.BASS_ATTRIB_VOL, volume))
            throw AudioEngine.BassFailure("set the queued volume");
        if (_queuedBuffer is not null && !BassApi.BASS_ChannelSetAttribute(_queuedBuffer.Channel, BASSAttribute.BASS_ATTRIB_VOL, volume))
            throw AudioEngine.BassFailure("set the queued buffer volume");
        if (_buffer is not null && !BassApi.BASS_ChannelSetAttribute(_buffer.Channel, BASSAttribute.BASS_ATTRIB_VOL, volume))
            throw AudioEngine.BassFailure("set the buffered output volume");
    }

    public int ReadFft(float[] buffer, int flags)
    {
        return BassMix.BASS_Mixer_ChannelGetData(MixerInput, buffer, flags);
    }

    public bool HasEnded()
    {
        if (BassApi.BASS_ChannelIsActive(_mixer) != BASSActive.BASS_ACTIVE_STOPPED) return false;
        _endedAt ??= Stopwatch.GetTimestamp();
        return Stopwatch.GetElapsedTime(_endedAt.Value).TotalSeconds >= _latency;
    }

    public void Dispose()
    {
        // Release the consumer before freeing the mixer it reads from.
        if (_device is { } device)
        {
            if (backend == AudioOutputBackend.Wasapi && BassWasapi.BASS_WASAPI_SetDevice(device))
                BassWasapi.BASS_WASAPI_Free();
            if (backend == AudioOutputBackend.Asio && BassAsio.BASS_ASIO_SetDevice(device))
                BassAsio.BASS_ASIO_Free();
        }
        if (_mixer != 0) BassApi.BASS_StreamFree(_mixer);
        _buffer?.Dispose();
        _queuedBuffer?.Dispose();
        if (backend == AudioOutputBackend.Default && _device is { } bassDevice && BassApi.BASS_SetDevice(bassDevice))
            BassApi.BASS_Free();
    }

    private void OpenDefault(int device, int? rate)
    {
        var flags = OperatingSystem.IsWindows() ? BASSInit.BASS_DEVICE_CPSPEAKERS : BASSInit.BASS_DEVICE_DEFAULT;
        if (!BassApi.BASS_Init(device, 44100, flags, IntPtr.Zero))
            throw Failure("open the output device");
        _device = BassApi.BASS_GetDevice();
        var info = BassApi.BASS_GetInfo() ?? throw Failure("read the output format");
        // Windows controls the hardware rate in BASS's built-in output. An explicit
        // rate here is the mixer rate, which Windows can resample to the device format.
        CreateMixer(rate ?? info.freq, info.speakers > 0 ? info.speakers : 2);
    }

    private void OpenWasapi(int device, BASS_CHANNELINFO sourceInfo, AudioOutputConfiguration configuration)
    {
        if (device == -1)
            device = EnumerateDevices(AudioOutputBackend.Wasapi).FirstOrDefault(candidate => candidate.IsDefault)?.Index
                     ?? throw new InvalidOperationException("Windows has no default WASAPI output device.");
        var info = BassWasapi.BASS_WASAPI_GetDeviceInfo(device)
                   ?? throw Failure("read the WASAPI device format");
        var flags = configuration.Exclusive ? BASSWASAPIInit.BASS_WASAPI_EXCLUSIVE : BASSWASAPIInit.BASS_WASAPI_SHARED;
        var rate = configuration.SampleRate ?? info.mixfreq;
        var channels = info.mixchans;
        if (configuration.Exclusive)
        {
            var rates = configuration.SampleRate is { } requested ? new[] { requested } : new[] { sourceInfo.freq, info.mixfreq };
            var formats = from candidateRate in rates.Distinct()
                          from candidateChannels in new[] { channels, Math.Min(channels, 2) }.Distinct()
                          select (candidateRate, candidateChannels);
            foreach (var format in formats)
            {
                rate = format.candidateRate;
                channels = format.candidateChannels;
                var support = (int)BassWasapi.BASS_WASAPI_CheckFormat(device, rate, channels, flags);
                if (support != -1) break;
                if (BassApi.BASS_ErrorGetCode() != BASSError.BASS_ERROR_FORMAT)
                    throw Failure("check the WASAPI exclusive format");
            }
        }

        CreateMixer(rate, channels);
        _wasapiDevice = device;
        _wasapiFlags = flags;
    }

    private void InitializeWasapi()
    {
        var exclusive = _wasapiFlags.HasFlag(BASSWASAPIInit.BASS_WASAPI_EXCLUSIVE);
        if (!BASS_WASAPI_Init(_wasapiDevice, 0, 0, _wasapiFlags, exclusive ? 0.1f : 0f, 0,
                new IntPtr(-1), new IntPtr(_mixer)))
            throw Failure($"open the {(exclusive ? "exclusive" : "shared")} output at {_rate} Hz");
        _device = _wasapiDevice;
    }

    private void OpenAsio(int device, int? rate)
    {
        if (!BassAsio.BASS_ASIO_Init(device, BASSASIOInit.BASS_ASIO_THREAD))
            throw Failure("open an ASIO driver");
        _device = BassAsio.BASS_ASIO_GetDevice();
        var info = BassAsio.BASS_ASIO_GetInfo() ?? throw Failure("read the ASIO driver format");
        if (info.outputs <= 0) throw new InvalidOperationException("The selected ASIO driver has no output channels.");

        var currentRate = BassAsio.BASS_ASIO_GetRate();
        if (rate is { } requested && requested != currentRate)
        {
            if (!BassAsio.BASS_ASIO_SetRate(requested)) throw Failure($"set the ASIO sample rate to {requested} Hz");
            currentRate = BassAsio.BASS_ASIO_GetRate();
            if (currentRate != requested)
                throw new InvalidOperationException($"The ASIO driver reported {currentRate} Hz after requesting {requested} Hz.");
        }
        if (currentRate <= 0 || !double.IsFinite(currentRate))
            throw Failure("read the ASIO sample rate");
        CreateMixer(checked((int)Math.Round(currentRate)), Math.Min(info.outputs, 2));
        if (!BassAsio.BASS_ASIO_ChannelEnableBASS(false, 0, _mixer, true))
            throw Failure("route audio to the ASIO output channels");
    }

    private void CreateMixer(int rate, int channels)
    {
        var flags = BassQueueMixer.Flags;
        if (backend != AudioOutputBackend.Default)
            flags |= BASSFlag.BASS_STREAM_DECODE | BASSFlag.BASS_MIXER_POSEX;
        _mixer = BassMix.BASS_Mixer_StreamCreate(rate, channels, flags);
        if (_mixer == 0 || !BassQueueMixer.Add(_mixer, MixerInput))
            throw AudioEngine.BassFailure("configure the output mixer");
        _rate = rate;
        _channels = channels;
    }

    private void SelectDevice()
    {
        var selected = backend switch
        {
            AudioOutputBackend.Wasapi => BassWasapi.BASS_WASAPI_SetDevice(_device!.Value),
            AudioOutputBackend.Asio => BassAsio.BASS_ASIO_SetDevice(_device!.Value),
            _ => true
        };
        if (!selected) throw Failure("select the active device");
    }

    private void UpdateWasapiLatency()
    {
        if (backend != AudioOutputBackend.Wasapi || !BassWasapi.BASS_WASAPI_SetDevice(_device!.Value)) return;
        var buffered = BassWasapi.BASS_WASAPI_GetData(IntPtr.Zero, (int)BASSData.BASS_DATA_AVAILABLE);
        if (buffered >= 0) SetLatency(buffered / ((float)_rate * _channels * sizeof(float)));
    }

    private void SetLatency(float seconds)
    {
        _latency = seconds;
        BassApi.BASS_ChannelSetAttribute(_mixer, BASSAttribute.BASS_ATTRIB_MIXER_LATENCY, seconds);
    }

    private InvalidOperationException Failure(string operation)
    {
        var error = backend == AudioOutputBackend.Asio ? BassAsio.BASS_ASIO_ErrorGetCode() : BassApi.BASS_ErrorGetCode();
        return new InvalidOperationException($"BASS {backend} could not {operation}. Audio error: {error} ({(int)error}).");
    }

    private static IEnumerable<Device> EnumerateDevices(AudioOutputBackend backend)
    {
        switch (backend)
        {
            case AudioOutputBackend.Wasapi:
                for (var index = 0; BassWasapi.BASS_WASAPI_GetDeviceInfo(index) is { } wasapi; index++)
                    if ((wasapi.flags & WasapiFilter) == BASSWASAPIDeviceInfo.BASS_DEVICE_ENABLED)
                        yield return new Device(index, new AudioOutputDevice(wasapi.id, wasapi.name),
                            wasapi.flags.HasFlag(BASSWASAPIDeviceInfo.BASS_DEVICE_DEFAULT));
                break;
            case AudioOutputBackend.Asio:
                for (var index = 0; BassAsio.BASS_ASIO_GetDeviceInfo(index) is { } asio; index++)
                    yield return new Device(index, new AudioOutputDevice($"{asio.name}|{asio.driver}", asio.name));
                break;
            default:
                for (var index = 1; BassApi.BASS_GetDeviceInfo(index) is { } bass; index++)
                    if (bass.flags.HasFlag(BASSDeviceInfo.BASS_DEVICE_ENABLED) && !string.IsNullOrEmpty(bass.id))
                        yield return new Device(index, new AudioOutputDevice(bass.id, bass.name));
                break;
        }
    }

    private sealed record Device(int Index, AudioOutputDevice Option, bool IsDefault = false);

    // WASAPIPROC_BASS (-1) asks BASSWASAPI to pull directly from the mixer handle.
    [DllImport("basswasapi", ExactSpelling = true)]
    private static extern bool BASS_WASAPI_Init(int device, int rate, int channels, BASSWASAPIInit flags,
        float buffer, float period, IntPtr callback, IntPtr user);
}
