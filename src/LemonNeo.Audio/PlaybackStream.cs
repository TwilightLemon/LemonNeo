using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Microsoft.Extensions.Logging;
using Un4seen.Bass;
using Un4seen.Bass.AddOn.Fx;
using BassApi = Un4seen.Bass.Bass;

namespace LemonNeo.Audio;

public sealed partial class AudioEngine
{
    /// <summary>One preparation, including after activation. Late controls never target a replacement stream.</summary>
    public sealed class PlaybackStream : IDisposable
    {
        private readonly AudioEngine _owner;
        private readonly Track _track;
        private readonly int _stream;
        private MixerProcessor? _mixer;
        private DSPPROC? _dsp;
        private int _compressor;
        private DecodeProfile _profile = new();
        private int _disposed;

        internal PlaybackStream(AudioEngine engine, Track currentTrack, int handle, int source, bool http,
            BassDownloadForwarder? forwarder)
        {
            _owner = engine;
            _track = currentTrack;
            _stream = handle;
            Source = source;
            IsHttp = http;
            Forwarder = forwarder;
        }

        internal bool IsHttp { get; }
        internal int Source { get; }
        internal BassDownloadForwarder? Forwarder { get; }
        private bool Active => _disposed == 0 && _owner._stream == _stream && !_owner._disposed;
        public int FftBinCount => FftBinCountValue;
        public bool IsQueued
        {
            get { lock (_owner._gate) return _disposed == 0 && _owner._output?.IsQueued(_stream) == true; }
        }

        public PlayerState State
        {
            get { lock (_owner._gate) return Active ? _owner.State : PlayerState.Stopped; }
        }

        public PlayerTimeline Timeline
        {
            get { lock (_owner._gate) return Active ? _owner.ReadTimeline(_track.Duration) : new(TimeSpan.Zero, _track.Duration); }
        }

        public bool TryGetFftData(Span<float> destination)
        {
            lock (_owner._gate) return Active && _owner.TryGetFftData(destination);
        }

        public Task SeekAsync(TimeSpan position, CancellationToken token = default) =>
            _owner.SeekAsync(this, position, token);

        /// <summary>Positions an independent decoder before it takes over playback. False means it is still buffering.</summary>
        public bool TrySetStartPosition(TimeSpan position)
        {
            lock (_owner._gate)
            {
                ObjectDisposedException.ThrowIf(_disposed != 0 || _owner._disposed, this);
                if (Active || IsQueued) throw new InvalidOperationException("The stream is already attached.");
                var bytes = BassApi.BASS_ChannelSeconds2Bytes(_stream, position.TotalSeconds);
                if (bytes < 0) throw BassFailure("convert the playback position");
                if (BassApi.BASS_ChannelSetPosition(_stream, bytes))
                {
                    ResetMixer();
                    return true;
                }

                var error = BassApi.BASS_ErrorGetCode();
                if (IsHttp && error is BASSError.BASS_ERROR_POSITION or BASSError.BASS_OK &&
                    BassApi.BASS_StreamGetFilePosition(Source, BASSStreamFilePosition.BASS_FILEPOS_CONNECTED) > 0)
                    return false;
                throw BassFailure("restore the playback position", error);
            }
        }

        public void SetVolume(double volume)
        {
            ValidateVolume(volume);
            lock (_owner._gate)
            {
                if (!Active) return;
                if (!BassApi.BASS_ChannelSetAttribute(_stream, BASSAttribute.BASS_ATTRIB_VOL, (float)volume))
                    throw BassFailure("set the stream volume");
                _owner._output?.SetVolume((float)volume);
                _owner._volume = (float)volume;
            }
        }

        private static void ValidateVolume(double volume)
        {
            if (!double.IsFinite(volume) || volume is < 0 or > 1)
                throw new ArgumentOutOfRangeException(nameof(volume), "Volume must be between 0 and 1.");
        }

        public void ApplyProfile(DecodeProfile profile)
        {
            lock (_owner._gate)
            {
                ObjectDisposedException.ThrowIf(_disposed != 0 || _owner._disposed, this);
                var next = profile.Normalize();
                try
                {
                    SetEffects(next, _profile);
                    _profile = next;
                }
                catch
                {
                    SetEffects(_profile, null);
                    throw;
                }
            }
        }

        private void SetEffects(DecodeProfile profile, DecodeProfile? previous)
        {
            if (profile.Speed != previous?.Speed &&
                !BassApi.BASS_ChannelSetAttribute(_stream, BASSAttribute.BASS_ATTRIB_TEMPO, (float)((profile.Speed - 1) * 100)))
                throw BassFailure("set playback speed");
            if (previous?.Compression != profile.Compression)
                SetCompression(profile.Compression);

            if (previous is not null && previous with { Speed = profile.Speed, Compression = profile.Compression } == profile) return;
            if (_mixer is null)
            {
                var info = BassApi.BASS_ChannelGetInfo(_stream);
                var mixer = new MixerProcessor(info.freq, info.chans);
                _dsp = (_, _, buffer, length, _) => ProcessBuffer(mixer, buffer, length);
                if (BassApi.BASS_ChannelSetDSP(_stream, _dsp, IntPtr.Zero, 10) == 0)
                    throw BassFailure("attach mixer");
                _mixer = mixer;
            }
            _mixer.Configure(profile);
            if (_owner._stream != _stream) ResetMixer();
        }

        internal void ResetMixer() => _mixer?.Reset();

        private static unsafe void ProcessBuffer(MixerProcessor mixer, IntPtr buffer, int length)
        {
            // The tempo stream is always BASS_SAMPLE_FLOAT. BASS owns the buffer for this call only.
            if (buffer != IntPtr.Zero && length > 0)
                mixer.Process(new Span<float>(buffer.ToPointer(), length / sizeof(float)));
        }

        private void SetCompression(CompressionMode mode)
        {
            if (mode == CompressionMode.Off)
            {
                if (_compressor != 0 && !BassApi.BASS_ChannelRemoveFX(_stream, _compressor))
                    throw BassFailure("disable compression");
                _compressor = 0;
                return;
            }
            if (_compressor == 0) _compressor = BassApi.BASS_ChannelSetFX(_stream, BASSFXType.BASS_FX_BFX_COMPRESSOR2, 0);
            var night = mode == CompressionMode.Night;
            var parameters = new BASS_BFX_COMPRESSOR2
            {
                fThreshold = night ? -22 : -14, fRatio = night ? 3 : 1.6f,
                fAttack = night ? 6 : 18, fRelease = night ? 280 : 180, fGain = 0,
                lChannel = BASSFXChan.BASS_BFX_CHANALL
            };
            if (_compressor == 0 || !BassApi.BASS_FXSetParameters(_compressor, parameters))
                throw BassFailure("set compression");
        }

        public AudioStreamInfo? AudioInfo
        {
            get
            {
                lock (_owner._gate)
                {
                    if (!_owner._streams.TryGetValue(_stream, out var owned) || !ReferenceEquals(owned, this)) return null;
                    float bitrate = 0;
                    var available = BassApi.BASS_ChannelGetAttribute(Source, BASSAttribute.BASS_ATTRIB_BITRATE, ref bitrate);
                    return BassAudioInfo.FromChannel(BassApi.BASS_ChannelGetInfo(Source), available ? bitrate : null);
                }
            }
        }

        public Task PauseAsync(bool fadeOut)
        {
            lock (_owner._gate)
            {
                if (!Active) return Task.CompletedTask;
                if (fadeOut) return _owner.BeginFadeOut();
                if (_owner.State == PlayerState.Playing || _owner._pendingPause is not null) _owner.PauseOutput();
                return Task.CompletedTask;
            }
        }

        public void Resume(bool fadeIn)
        {
            lock (_owner._gate)
            {
                if (Active && _owner.State == PlayerState.Paused) _owner.ResumeOutput(fadeIn);
            }
        }

        public void Activate(double volume, bool fadeIn, bool startPaused)
        {
            ValidateVolume(volume);
            lock (_owner._gate)
            {
                _owner.ThrowIfDisposed();
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (!_owner._streams.TryGetValue(_stream, out var owned) || !ReferenceEquals(owned, this))
                    throw new ObjectDisposedException(nameof(PlaybackStream));
                if (!BassApi.BASS_ChannelSetAttribute(_stream, BASSAttribute.BASS_ATTRIB_VOL, (float)volume))
                    throw BassFailure("set the stream volume");
                if (_owner._stream == _stream)
                {
                    _owner._output?.SetVolume((float)volume);
                    _owner._volume = (float)volume;
                    if (_owner.State == PlayerState.Paused && !startPaused) _owner.ResumeOutput(fadeIn);
                    return;
                }

                _owner.StopOutput();
                _owner._output = BassOutput.Start(_stream, _owner._device,
                    _owner.OutputConfiguration, !startPaused, fadeIn);
                _owner._stream = _stream;
                _owner._volume = (float)volume;
                _owner.State = startPaused ? PlayerState.Paused : PlayerState.Playing;
                _owner._logger.LogInformation("Now playing {Title}.", _track.Title);
            }
        }

        /// <summary>The decoder stays owned by the caller until the audible handoff.</summary>
        public bool QueueNext(PlaybackStream next)
        {
            lock (_owner._gate)
            {
                if (!Active || next._owner != _owner || next._disposed != 0 || next == this) return false;
                if (!BassApi.BASS_ChannelSetAttribute(next._stream, BASSAttribute.BASS_ATTRIB_VOL, _owner._volume))
                    throw BassFailure("set the next stream volume");
                return _owner._output!.Queue(next._stream, _owner._device, _owner._volume);
            }
        }

        /// <summary>Commit the logical switch only when the output has reached the next source.</summary>
        public bool TryAdvanceTo(PlaybackStream next, out PlayerTimeline final)
        {
            final = null!;
            lock (_owner._gate)
            {
                if (!Active || next._owner != _owner || next._disposed != 0 || _owner.State != PlayerState.Playing ||
                    !_owner._output!.TryPromote(next._stream, out var last, out var consumed)) return false;
                var duration = _owner.ChannelTime(BassApi.BASS_ChannelGetLength(_stream)) ?? _track.Duration;
                final = new PlayerTimeline(_owner.ChannelTime(last) ?? TimeSpan.Zero, duration, true, consumed);
                _owner._stream = next._stream;
                _owner._fftTimestamp = 0;
                _owner._logger.LogInformation("Gapless playback advanced to {Title}.", next._track.Title);
                return true;
            }
        }

        /// <summary>Detach an upcoming input, optionally rewinding prefetched PCM for manual playback.</summary>
        public bool Unqueue(bool keepCurrent, bool reuse)
        {
            lock (_owner._gate)
            {
                if (_disposed != 0 || _owner._output is not { } output || !output.IsQueued(_stream)) return false;
                if (!output.TryUnqueue())
                {
                    if (keepCurrent) _owner.ReopenOutput(_owner.OutputConfiguration, _owner.OutputConfiguration);
                    else _owner.StopOutput();
                }
                if (!reuse) return false;
                if (BassApi.BASS_ChannelGetPosition(_stream) == 0) return true;
                if (!BassApi.BASS_ChannelSetPosition(_stream, 0L)) return false;
                ResetMixer();
                return true;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) _owner.ReleaseStream(_stream, this);
        }
    }
}
