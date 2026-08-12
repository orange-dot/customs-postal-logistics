using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CustomsPostalLogistics.Xray.Serial;

internal static class XrayV2Wire
{
    internal const byte OperationRequest = 0x01;
    internal const byte StatusRequest = 0x02;
    internal const byte OperationResult = 0x81;
    private const int HeaderSize = 7;
    private const int ChecksumSize = 4;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static async Task WriteAsync(
        Stream stream,
        XrayV2WireMessage message,
        int maximumPayload,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        if (payload.Length is 0 || payload.Length > maximumPayload)
        {
            throw new XrayV2ProtocolException("payload-size-invalid");
        }
        var frame = new byte[HeaderSize + payload.Length + ChecksumSize];
        frame[0] = (byte)'X';
        frame[1] = (byte)'R';
        frame[2] = 2;
        frame[3] = 0;
        frame[4] = message.FrameKind;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(5), checked((ushort)payload.Length));
        payload.CopyTo(frame, HeaderSize);
        BinaryPrimitives.WriteUInt32BigEndian(
            frame.AsSpan(frame.Length - ChecksumSize),
            Crc32(frame.AsSpan(0, frame.Length - ChecksumSize)));
        await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<XrayV2WireMessage> ReadAsync(
        Stream stream,
        int maximumPayload,
        CancellationToken cancellationToken)
    {
        var header = new byte[HeaderSize];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (header[0] != 'X' || header[1] != 'R' || header[2] != 2 || header[3] != 0)
        {
            throw new XrayV2ProtocolException("invalid-frame-header");
        }
        var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(5));
        if (length is 0 || length > maximumPayload)
        {
            throw new XrayV2ProtocolException("payload-size-invalid");
        }
        var tail = new byte[length + ChecksumSize];
        await stream.ReadExactlyAsync(tail, cancellationToken).ConfigureAwait(false);
        var checksumInput = new byte[HeaderSize + length];
        header.CopyTo(checksumInput, 0);
        tail.AsSpan(0, length).CopyTo(checksumInput.AsSpan(HeaderSize));
        if (Crc32(checksumInput) != BinaryPrimitives.ReadUInt32BigEndian(tail.AsSpan(length)))
        {
            throw new XrayV2ProtocolException("checksum-mismatch");
        }
        try
        {
            var message = JsonSerializer.Deserialize<XrayV2WireMessage>(tail.AsSpan(0, length), JsonOptions)
                ?? throw new XrayV2ProtocolException("empty-payload");
            return message with { FrameKind = header[4] };
        }
        catch (JsonException error)
        {
            throw new XrayV2ProtocolException("invalid-json", error);
        }
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var current in bytes)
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

internal sealed record XrayV2WireMessage(
    [property: JsonIgnore] byte FrameKind,
    string OperationId,
    string? PayloadHash,
    long DeviceEpoch,
    long LineOwnerEpoch,
    string? OperationKind,
    string? Status,
    string? Code);

internal sealed class XrayV2ProtocolException(string code, Exception? inner = null) : Exception(code, inner)
{
    internal string Code { get; } = code;
}
