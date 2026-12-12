namespace LemonNeo.Core.Playback;

/// <summary>One float PCM processor per stream. Prepare new filters off the audio thread.</summary>
public sealed class MixerProcessor
{
    private readonly int _sampleRate;
    private readonly int _channels;
    private readonly int _fadeFrames;
    private readonly float[] _copy;
    private Chain _active;
    private Chain? _pending;
    private Chain? _previous;
    private int _remaining;
    private int _reset;

    public MixerProcessor(int sampleRate, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        _sampleRate = sampleRate;
        _channels = channels;
        _copy = new float[channels];
        _fadeFrames = Math.Max(1, sampleRate / 100);
        _active = new Chain(new DecodeProfile(), sampleRate, channels);
    }

    public void Configure(DecodeProfile profile) =>
        Interlocked.Exchange(ref _pending, new Chain(profile.Normalize(), _sampleRate, _channels));

    public void Reset() => Interlocked.Exchange(ref _reset, 1);

    // Called serially by the decoder. No locks, managed allocations or UI work.
    public void Process(Span<float> samples)
    {
        if (Interlocked.Exchange(ref _reset, 0) != 0)
        {
            _active = Interlocked.Exchange(ref _pending, null) ?? _active;
            _previous = null;
            _active.Clear();
        }
        if (_previous is null && Interlocked.Exchange(ref _pending, null) is { } next)
        {
            _previous = _active;
            _active = next;
            _remaining = _fadeFrames;
        }
        var copy = _copy.AsSpan();
        while (_previous is { } old && samples.Length >= _channels)
        {
            var frame = samples[.._channels];
            frame.CopyTo(copy);
            old.Process(copy);
            _active.Process(frame);
            var mix = (float)--_remaining / _fadeFrames;
            for (var i = 0; i < _channels; i++) frame[i] += (copy[i] - frame[i]) * mix;
            if (_remaining == 0) _previous = null;
            samples = samples[_channels..];
        }
        if (_active.Bypass) return;
        while (samples.Length >= _channels)
        {
            _active.Process(samples[.._channels]);
            samples = samples[_channels..];
        }
    }

    private sealed class Chain
    {
        private readonly Biquad[] _filters;
        private readonly State[] _states;
        private readonly double _gain, _width, _feed, _lowPass;
        private double _lowSide;
        public bool Bypass { get; }

        public Chain(DecodeProfile profile, int rate, int channels)
        {
            if (channels != 2) profile = profile with { WidthPercent = 100, Crossfeed = CrossfeedLevel.Off };
            var response = new EqualizerResponse(profile, rate);
            _filters = response.Filters.ToArray();
            _states = new State[_filters.Length * channels];
            _gain = Math.Pow(10, response.PreampDb() / 20);
            _width = profile.WidthPercent / 100d;
            _feed = profile.Crossfeed switch
            {
                CrossfeedLevel.Light => .18, CrossfeedLevel.Natural => .32, CrossfeedLevel.Strong => .48, _ => 0
            };
            _lowPass = 1 - Math.Exp(-Math.Tau * 700 / rate);
            Bypass = _filters.Length == 0 && _gain == 1 && _width == 1 && _feed == 0;
        }

        public void Clear()
        {
            Array.Clear(_states);
            _lowSide = 0;
        }

        public void Process(Span<float> frame)
        {
            if (frame.Length != 2)
            {
                var index = 0;
                for (var ch = 0; ch < frame.Length; ch++)
                {
                    var x = frame[ch] * _gain;
                    foreach (ref readonly var b in _filters.AsSpan())
                        x = _states[index++].Filter(x, in b);
                    frame[ch] = float.IsFinite((float)x) ? (float)x : 0;
                }
                return;
            }

            // Interleave independent left/right filter chains so each stage
            // loads the coefficients once and the CPU can overlap both sides.
            var left = frame[0] * _gain;
            var right = frame[1] * _gain;
            for (var i = 0; i < _filters.Length; i++)
            {
                ref readonly var b = ref _filters[i];
                left = _states[i].Filter(left, in b);
                right = _states[i + _filters.Length].Filter(right, in b);
            }
            frame[0] = float.IsFinite((float)left) ? (float)left : 0;
            frame[1] = float.IsFinite((float)right) ? (float)right : 0;
            if (_width == 1 && _feed == 0) return;
            var mid = (frame[0] + frame[1]) * .5;
            var side = (frame[0] - frame[1]) * .5;
            // Feed a low-passed, phase-lagged fraction of the opposite channel to each ear.
            // Subtracting the same fraction from the near ear preserves centered material.
            _lowSide += _lowPass * (side - _lowSide);
            side = (side - _feed * _lowSide) * _width;
            frame[0] = (float)(mid + side);
            frame[1] = (float)(mid - side);
        }

        private struct State
        {
            private double _z1, _z2;

            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
            public double Filter(double x, in Biquad b)
            {
                var y = b.B0 * x + _z1;
                _z1 = b.B1 * x - b.A1 * y + _z2;
                _z2 = b.B2 * x - b.A2 * y;
                return y;
            }
        }
    }
}
