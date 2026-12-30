using System.Buffers.Binary;

namespace PiLink;

public enum Profile { V3Unknown, V3_15625, V3_20000, LegacyU16 }

public sealed record Frame(long Sequence, string Encoding, int[] Samples, byte[] Bytes,
    int? SampleRateHz, long ReceivedElapsedUs, bool Discontinuous);

/// <summary>Use one decoder per connection and feed ordered notifications on one thread.</summary>
public sealed class FrameDecoder(Profile profile = Profile.V3Unknown)
{
    readonly byte[] marker = profile == Profile.LegacyU16
        ? [0x80, 0xf0, 0xf1, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8]
        : [0xa5, 0x5a, 0xc3, 0x3c];
    readonly byte[] buffer = new byte[profile == Profile.LegacyU16 ? 4110 : 3119];
    readonly int? rate = profile switch
    {
        Profile.V3_15625 => 15625,
        Profile.V3_20000 => 20000,
        _ => null
    };
    int count;
    long lastUs = -1;
    long? previous;
    bool lost;

    public IReadOnlyList<Frame> Feed(ReadOnlySpan<byte> chunk, long elapsedUs)
    {
        if (elapsedUs < 0 || elapsedUs < lastUs)
            throw new ArgumentOutOfRangeException(nameof(elapsedUs));
        if (chunk.IsEmpty) return [];
        if (count > 0 && elapsedUs - lastUs > 500_000)
        {
            count = 0;
            lost = true;
        }
        lastUs = elapsedUs;
        var frames = new List<Frame>();
        while (!chunk.IsEmpty)
        {
            int n = Math.Min(buffer.Length - count, chunk.Length);
            chunk[..n].CopyTo(buffer.AsSpan(count));
            chunk = chunk[n..];
            count += n;
            Drain(frames);
        }
        return frames;
    }

    void Drain(List<Frame> frames)
    {
        bool legacy = profile == Profile.LegacyU16;
        ReadOnlySpan<byte> pending = buffer.AsSpan(0, count);
        while (!pending.IsEmpty)
        {
            int prefix = Math.Min(marker.Length, pending.Length);
            if (!pending[..prefix].SequenceEqual(marker.AsSpan(0, prefix)))
            {
                lost = true;
                pending = pending[1..];
                continue;
            }
            if (pending.Length < 13) break;
            int size = legacy ? buffer.Length : FrameSize(pending);
            if (pending.Length < size) break;
            var raw = pending[..size];
            int[]? samples = legacy ? UnpackLegacy(raw) : UnpackV3(raw);
            if (samples == null)
            {
                lost = true;
                pending = pending[1..];
                continue;
            }
            long seq = legacy ? BinaryPrimitives.ReadUInt32LittleEndian(raw[10..]) : Word(raw[7..]);
            if (seq != previous)
            {
                long mask = legacy ? 0xffffffffL : 0xffff;
                bool gap = previous.HasValue && ((previous.Value + 1) & mask) != seq;
                string format = legacy ? "U16" : raw[5] == 2 ? "RAW12" : "Delta64";
                frames.Add(new(seq, format, samples, raw.ToArray(), rate, lastUs, lost || gap));
                previous = seq;
                lost = false;
            }
            pending = pending[size..];
        }
        pending.CopyTo(buffer);
        count = pending.Length;
    }

    static ushort Word(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadUInt16LittleEndian(p);

    static int FrameSize(ReadOnlySpan<byte> p)
    {
        if (p[4] != 3 || Word(p[9..]) != 2048) return 0;
        int n = Word(p[11..]);
        return (p[5], p[6], n) switch
        {
            (2, 0, 3072) or (3, 64, >= 1120 and <= 3104) => n + 15,
            _ => 0
        };
    }

    static int[] UnpackLegacy(ReadOnlySpan<byte> p)
    {
        var values = new int[2048];
        for (int i = 0; i < values.Length; i++) values[i] = Word(p[(14 + 2 * i)..]);
        return values;
    }

    static int[]? UnpackV3(ReadOnlySpan<byte> p)
    {
        if (p.IsEmpty) return null;
        int crc = 0xffff;
        foreach (byte b in p[4..^2])
        {
            crc ^= b << 8;
            for (int j = 0; j < 8; j++)
                crc = (crc << 1) ^ ((crc & 0x8000) == 0 ? 0 : 0x1021);
        }
        if ((crc & 0xffff) != Word(p[^2..])) return null;
        bool raw = p[5] == 2;
        var data = p[13..^2];
        var samples = new int[2048];
        int k = 0, i = 0;
        for (int block = 0; block < 32; block++)
        {
            if (i == data.Length) return null;
            int mode = raw ? 0 : data[i++];
            int value = 0;
            if (mode != 0)
            {
                if (mode is not (4 or 6 or 8 or 10 or 12) || i + 2 > data.Length) return null;
                value = BinaryPrimitives.ReadInt16LittleEndian(data[i..]);
                if (value is < -2048 or > 2047) return null;
                samples[k++] = value;
                i += 2;
            }
            int width = mode == 0 ? 12 : mode;
            int bits = 0, available = 0;
            for (int j = mode == 0 ? 0 : 1; j < 64; j++)
            {
                while (available < width)
                {
                    if (i == data.Length) return null;
                    bits |= data[i++] << available;
                    available += 8;
                }
                int signed = (bits << (32 - width)) >> (32 - width);
                bits >>= width;
                available -= width;
                value = mode == 0 ? signed : value + signed;
                if (value is < -2048 or > 2047) return null;
                samples[k++] = value;
            }
        }
        return i == data.Length ? samples : null;
    }
}
