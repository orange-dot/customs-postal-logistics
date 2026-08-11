using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CustomsPostalLogistics.Xray.Serial;

internal static class XraySerialWire
{
    internal const byte AcquireRequest = 0x01;
    internal const byte ClearRequest = 0x02;
    internal const byte Ready = 0x81;
    internal const byte AcquisitionAccepted = 0x82;
    internal const byte ItemDisplayed = 0x83;
    internal const byte EvidenceReady = 0x84;
    internal const byte ItemCleared = 0x85;
    internal const byte DeviceBusy = 0xc1;
    internal const byte DeviceFault = 0xc2;

    private const int HeaderSize = 7;
    private const int ChecksumSize = 4;
    private static readonly byte[] Magic = [(byte)'X', (byte)'R'];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static async Task WriteAsync(
        Stream stream,
        byte address,
        int maxPayloadBytes,
        byte kind,
        XraySerialBody body,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(body, JsonOptions);
        if (payload.Length > maxPayloadBytes)
        {
            throw new XraySerialProtocolException("payload-too-large");
        }
        var frame = new byte[HeaderSize + payload.Length + ChecksumSize];
        Magic.CopyTo(frame, 0);
        frame[2] = 1;
        frame[3] = address;
        frame[4] = kind;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(5), checked((ushort)payload.Length));
        payload.CopyTo(frame, HeaderSize);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(frame.Length - ChecksumSize), Crc32(frame.AsSpan(0, frame.Length - ChecksumSize)));
        await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<XraySerialFrame> ReadAsync(
        Stream stream,
        byte address,
        int maxPayloadBytes,
        CancellationToken cancellationToken)
    {
        var header = new byte[HeaderSize];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (header[0] != Magic[0] || header[1] != Magic[1])
        {
            throw new XraySerialProtocolException("invalid-magic");
        }
        if (header[2] != 1)
        {
            throw new XraySerialProtocolException("unsupported-version");
        }
        if (header[3] != address)
        {
            throw new XraySerialProtocolException("device-address-mismatch");
        }
        var payloadLength = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(5));
        if (payloadLength > maxPayloadBytes)
        {
            throw new XraySerialProtocolException("payload-too-large");
        }
        var tail = new byte[payloadLength + ChecksumSize];
        await stream.ReadExactlyAsync(tail, cancellationToken).ConfigureAwait(false);
        var checksumInput = new byte[HeaderSize + payloadLength];
        header.CopyTo(checksumInput, 0);
        tail.AsSpan(0, payloadLength).CopyTo(checksumInput.AsSpan(HeaderSize));
        var expected = BinaryPrimitives.ReadUInt32BigEndian(tail.AsSpan(payloadLength));
        if (Crc32(checksumInput) != expected)
        {
            throw new XraySerialProtocolException("checksum-mismatch");
        }
        try
        {
            var body = JsonSerializer.Deserialize<XraySerialBody>(tail.AsSpan(0, payloadLength), JsonOptions)
                ?? throw new XraySerialProtocolException("empty-body");
            return new XraySerialFrame(header[4], body);
        }
        catch (JsonException error)
        {
            throw new XraySerialProtocolException("invalid-json", error);
        }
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

internal sealed record XraySerialBody(
    string? CorrelationId,
    string? StudyReference,
    string? EvidenceReference,
    string? Code);

internal readonly record struct XraySerialFrame(byte Kind, XraySerialBody Body);

internal sealed class XraySerialProtocolException : Exception
{
    internal XraySerialProtocolException(string code, Exception? innerException = null)
        : base(code, innerException) => Code = code;

    internal string Code { get; }
}
