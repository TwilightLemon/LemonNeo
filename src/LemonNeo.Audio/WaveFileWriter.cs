using System.Buffers.Binary;
using System.Security.Cryptography;
using Un4seen.Bass;
using Un4seen.Bass.AddOn.Enc;
using Un4seen.Bass.AddOn.EncFlac;
using BassApi = Un4seen.Bass.Bass;

namespace LemonNeo.Audio;

public sealed class FlacEncodingException(string message) : IOException(message);

/// <summary>Consumes sequential WAV bytes. Only the bounded header and a partial frame need to survive a write.</summary>
public sealed class WaveFileWriter(AudioEngine? engine, string path) : IDisposable
{
    private const int BlockSize = 65536;
    private readonly byte[] _buffer = new byte[BlockSize];
    private readonly TaskCompletionSource _lifetime = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private FileStream? _original;
    private WaveHeader _format;
    private long _length;
    private long _expected;
    private int _buffered;
    private int _stream;
    private int _encoder;
    private float[]? _samples;
    private IncrementalHash? _pcm;
    private byte[]? _digest;

    public bool Encoded => _pcm != null;
    public bool EncoderUnavailable { get; private set; }
    public long? ExpectedLength => _expected > 0 ? _expected : null;
    public int Bitrate(long bytes) => Math.Max(1, (int)Math.Round(bytes * 0.008 * _format.SampleRate / _format.Frames));

    public void Write(ReadOnlySpan<byte> bytes)
    {
        _length += bytes.Length;
        if (_original != null)
        {
            _original.Write(bytes);
            return;
        }
        if (!Encoded)
        {
            var take = Math.Min(bytes.Length, BlockSize - _buffered);
            bytes[..take].CopyTo(_buffer.AsSpan(_buffered));
            _buffered += take;
            bytes = bytes[take..];
            var prefix = _buffer.AsSpan(0, _buffered);
            var header = WaveHeader.Probe(prefix);
            if (header is null && _buffered < BlockSize) return;
            _expected = 8L + BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..]);
            _format = header.GetValueOrDefault();
            if (_format.DataLength == 0 || !StartEncoder())
            {
                EncoderUnavailable = _format.DataLength != 0;
                _original = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, BlockSize);
                _original.Write(prefix);
                _original.Write(bytes);
                return;
            }
            _buffered = 0;
            // The final RIFF padding byte is not part of a 24-bit mono sample.
            WritePcm(prefix[_format.Offset..], _format.Offset);
        }
        WritePcm(bytes, _length - bytes.Length);
    }

    private bool StartEncoder()
    {
        if (engine?.TryBeginEncoding(_lifetime.Task) != true) return false;
        try
        {
            // Load the dependency before the codec on platforms with a private native directory.
            if (BassEnc.BASS_Encode_GetVersion() == 0) return false;
            _stream = BassApi.BASS_StreamCreate(_format.SampleRate, _format.Channels,
                BASSFlag.BASS_STREAM_DECODE | BASSFlag.BASS_SAMPLE_FLOAT, BASSStreamProc.STREAMPROC_DUMMY);
            if (_stream == 0) return false;
            _encoder = BassEnc_Flac.BASS_Encode_FLAC_StartFile(_stream,
                FormattableString.Invariant($"-5 -V --until={_format.Frames}"),
                _format.Bits == 16 ? BASSEncode.BASS_ENCODE_FP_16BIT : BASSEncode.BASS_ENCODE_FP_24BIT, path);
            if (_encoder == 0) return false;
            _pcm = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            _samples = new float[BlockSize / 2];
            return true;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    private void WritePcm(ReadOnlySpan<byte> bytes, long position)
    {
        if (_length > _expected) throw new InvalidDataException("Extra bytes after WAV data.");
        var remaining = _format.Offset + (long)_format.DataLength - position;
        if (remaining <= 0) return;
        bytes = bytes[..(int)Math.Min(bytes.Length, remaining)];
        _pcm!.AppendData(bytes);
        while (!bytes.IsEmpty)
        {
            var take = Math.Min(bytes.Length, BlockSize - _buffered);
            bytes[..take].CopyTo(_buffer.AsSpan(_buffered));
            bytes = bytes[take..];
            _buffered += take;
            var length = _buffered - _buffered % _format.FrameSize;
            if (length == 0) break;
            var width = _format.Bits / 8;
            var count = length / width;
            for (int i = 0, j = 0; i < count; i++, j += width)
            {
                _samples![i] = width == 2
                    ? BinaryPrimitives.ReadInt16LittleEndian(_buffer.AsSpan(j)) / 32768f
                    : (_buffer[j] | (_buffer[j + 1] << 8) | ((sbyte)_buffer[j + 2] << 16)) / 8388608f;
            }
            if (!BassEnc.BASS_Encode_Write(_encoder, _samples, count * sizeof(float)))
                throw new FlacEncodingException("Could not encode FLAC samples.");
            _buffered -= length;
            _buffer.AsSpan(length, _buffered).CopyTo(_buffer);
        }
    }

    public void Finish()
    {
        if (_expected == 0 || _length != _expected || (Encoded && _buffered != 0))
            throw new InvalidDataException("Incomplete WAV data.");
        if (_original != null)
        {
            _original.Dispose();
            return;
        }
        var encoder = _encoder;
        _encoder = 0;
        if (!BassEnc.BASS_Encode_Stop(encoder)) throw new FlacEncodingException("Could not finalize FLAC.");
        _digest = _pcm!.GetHashAndReset();
    }

    /// <summary>Verify the published sample representation, including any changes made by tag writers.</summary>
    public void Verify(CancellationToken token, Action<double>? progress = null)
    {
        if (!Encoded) return;
        token.ThrowIfCancellationRequested();
        // The continuation after writing tags may run on another thread, including one using an output device.
        if (!BassApi.BASS_SetDevice(0)) throw new FlacEncodingException("Cannot select the FLAC decoder device.");
        var decoder = BassApi.BASS_StreamCreateFile(path, 0, 0, BASSFlag.BASS_STREAM_DECODE | BASSFlag.BASS_SAMPLE_FLOAT);
        if (decoder == 0) throw new FlacEncodingException("Cannot open encoded FLAC.");
        try
        {
            var info = BassApi.BASS_ChannelGetInfo(decoder);
            if (info == null || info.freq != _format.SampleRate || info.chans != _format.Channels ||
                info.origres != _format.Bits || info.ctype != BASSChannelType.BASS_CTYPE_STREAM_FLAC)
                throw new FlacEncodingException("FLAC format verification failed.");
            var width = _format.Bits / 8;
            var capacity = BlockSize / _format.FrameSize * _format.Channels;
            long decoded = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var read = BassApi.BASS_ChannelGetData(decoder, _samples, capacity * sizeof(float));
                if (read <= 0) break;
                var count = read / sizeof(float);
                for (int i = 0, j = 0; i < count; i++, j += width)
                {
                    var value = (int)(_samples![i] * (width == 2 ? 32768f : 8388608f));
                    _buffer[j] = (byte)value;
                    _buffer[j + 1] = (byte)(value >> 8);
                    if (width == 3) _buffer[j + 2] = (byte)(value >> 16);
                }
                _pcm!.AppendData(_buffer, 0, count * width);
                decoded += count * width;
                progress?.Invoke((double)decoded / _format.DataLength);
            }
            if (BassApi.BASS_ErrorGetCode() != BASSError.BASS_ERROR_ENDED || decoded != _format.DataLength ||
                !_pcm!.GetHashAndReset().AsSpan().SequenceEqual(_digest))
                throw new FlacEncodingException("FLAC sample verification failed.");
        }
        finally { BassApi.BASS_StreamFree(decoder); }
    }

    public void Dispose()
    {
        try
        {
            if (_encoder != 0) BassEnc.BASS_Encode_Stop(_encoder);
            _encoder = 0;
            if (_stream != 0) BassApi.BASS_StreamFree(_stream);
            _stream = 0;
            _original?.Dispose();
            _pcm?.Dispose();
        }
        finally { _lifetime.TrySetResult(); }
    }
}
