using System.Buffers.Binary;

namespace Asswipe.Client.Audio;

/// <summary>Reads .wav files: 8, 16, 24 and 32 bit PCM and 32 bit float, any rate and channel count.</summary>
public static class WavReader
{
    private const ushort Pcm = 1, Float = 3, Extensible = 0xFFFE;

    public static AudioClip Read(ReadOnlySpan<byte> file)
    {
        if (file.Length < 12 || !file[..4].SequenceEqual("RIFF"u8) || !file.Slice(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Not a WAV file.");

        int format = 0, channels = 0, rate = 0, bits = 0;
        for (int at = 12; at + 8 <= file.Length;)
        {
            var id = file.Slice(at, 4);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(file[(at + 4)..]);
            at += 8;
            // Some writers leave the size of the last chunk wrong: take what is there.
            var chunk = file.Slice(at, (int)Math.Min(size, file.Length - at));
            if (id.SequenceEqual("fmt "u8))
            {
                if (chunk.Length < 16) throw new InvalidDataException("WAV format chunk is too short.");
                format = BinaryPrimitives.ReadUInt16LittleEndian(chunk);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..]);
                if (format == Extensible && chunk.Length >= 26) format = BinaryPrimitives.ReadUInt16LittleEndian(chunk[24..]);
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (channels <= 0 || rate <= 0) throw new InvalidDataException("WAV data comes before its format.");
                return AudioClip.FromInterleaved(Decode(chunk, format, bits), channels, rate);
            }
            long next = at + size + (size & 1); // chunks are padded to even
            if (next > file.Length) break;
            at = (int)next;
        }
        throw new InvalidDataException("WAV file has no data.");
    }

    private static float[] Decode(ReadOnlySpan<byte> data, int format, int bits)
    {
        int bytes = bits / 8;
        bool known = (format == Pcm && bits is 8 or 16 or 24 or 32) || (format == Float && bits == 32);
        if (!known) throw new InvalidDataException($"WAV format {format} at {bits} bits isn't supported (use PCM or 32 bit float).");
        var samples = new float[data.Length / bytes];
        for (int i = 0; i < samples.Length; i++)
        {
            var s = data.Slice(i * bytes, bytes);
            samples[i] = (format, bits) switch
            {
                (Float, _) => BinaryPrimitives.ReadSingleLittleEndian(s),
                (_, 8) => (s[0] - 128) / 128f,
                (_, 16) => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
                (_, 24) => (s[0] << 8 | s[1] << 16 | s[2] << 24) / 2147483648f,
                _ => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
            };
        }
        return samples;
    }
}
