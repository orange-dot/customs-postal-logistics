using System.Buffers.Binary;
using System.Text.Json;

namespace XrayChecks;

internal static class SerialFixture
{
    internal static byte[] Frame(byte address, byte kind, object body, bool corrupt = false)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(body, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });
        var frame = new byte[7 + payload.Length + 4];
        frame[0] = (byte)'X';
        frame[1] = (byte)'R';
        frame[2] = 1;
        frame[3] = address;
        frame[4] = kind;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(5), checked((ushort)payload.Length));
        payload.CopyTo(frame, 7);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(frame.Length - 4), Crc32(frame.AsSpan(0, frame.Length - 4)));
        if (corrupt)
        {
            frame[^1] ^= 0xff;
        }
        return frame;
    }

    internal static byte[] Join(params byte[][] values)
    {
        var result = new byte[values.Sum(value => value.Length)];
        var offset = 0;
        foreach (var value in values)
        {
            value.CopyTo(result, offset);
            offset += value.Length;
        }
        return result;
    }

    private static uint Crc32(ReadOnlySpan<byte> value)
    {
        var crc = uint.MaxValue;
        foreach (var current in value)
        {
            crc ^= current;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ (0xedb88320u & unchecked((uint)-(int)(crc & 1)));
            }
        }
        return ~crc;
    }
}
