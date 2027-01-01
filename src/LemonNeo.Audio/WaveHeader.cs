using static System.Buffers.Binary.BinaryPrimitives;

namespace LemonNeo.Audio;

internal readonly record struct WaveHeader(int SampleRate, int Channels, int Bits, int Offset, uint DataLength)
{
    public int FrameSize => Channels * (Bits / 8);
    public long Frames => DataLength / FrameSize;

    // A null result means an incomplete prefix. A default header means preserve this WAV.
    public static WaveHeader? Probe(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12) return null;
        if (!bytes.StartsWith("RIFF"u8) || !bytes[8..].StartsWith("WAVE"u8))
            throw new InvalidDataException("Invalid WAV signature.");
        long end = 8L + ReadUInt32LittleEndian(bytes[4..]);
        ReadOnlySpan<byte> format = default;
        for (var pos = 12; pos <= bytes.Length - 8;)
        {
            var id = bytes.Slice(pos, 4);
            var size = ReadUInt32LittleEndian(bytes[(pos + 4)..]);
            pos += 8;
            long next = pos + (long)size + (size & 1);
            if (next > end) throw new InvalidDataException("Invalid WAV chunk length.");
            if (id.SequenceEqual("data"u8))
            {
                if (format.Length < 16 || size == 0) throw new InvalidDataException("Missing WAV format or samples.");
                if (next != end) return default(WaveHeader); // Preserve trailing metadata.
                var tag = ReadUInt16LittleEndian(format);
                var channels = ReadUInt16LittleEndian(format[2..]);
                var rate = ReadInt32LittleEndian(format[4..]);
                var bits = ReadUInt16LittleEndian(format[14..]);
                if (channels is not (1 or 2) || bits is not (16 or 24) || rate is <= 0 or > 655350)
                    return default(WaveHeader);
                if (tag == 0xfffe)
                {
                    if (format.Length < 40 || ReadUInt16LittleEndian(format[16..]) < 22 ||
                        ReadUInt16LittleEndian(format[18..]) != bits ||
                        new Guid(format[24..40]) != new Guid("00000001-0000-0010-8000-00aa00389b71"))
                        return default(WaveHeader);
                    var mask = ReadUInt32LittleEndian(format[20..]);
                    if (mask != 0 && mask != (channels == 1 ? 4 : 3)) return default(WaveHeader);
                }
                else if (tag != 1) return default(WaveHeader);

                var header = new WaveHeader(rate, channels, bits, pos, size);
                if (ReadUInt16LittleEndian(format[12..]) != header.FrameSize || size % header.FrameSize != 0)
                    throw new InvalidDataException("Invalid WAV frame alignment.");
                return header;
            }

            if (id.SequenceEqual("fmt "u8))
            {
                if (!format.IsEmpty || size < 16) throw new InvalidDataException("Invalid WAV format.");
                if (next > bytes.Length) return null;
                format = bytes.Slice(pos, (int)size);
            }
            else if (!id.SequenceEqual("JUNK"u8) && !id.SequenceEqual("PAD "u8))
                return default(WaveHeader);
            if (next > bytes.Length) return null;
            pos = (int)next;
        }
        return null;
    }
}
