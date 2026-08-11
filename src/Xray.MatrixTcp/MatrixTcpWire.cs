using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CustomsPostalLogistics.Xray.MatrixTcp;

internal static class MatrixTcpWire
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static async Task WriteAsync(
        Stream stream,
        MatrixEnvelope envelope,
        int maxFrameBytes,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        if (payload.Length == 0 || payload.Length > maxFrameBytes)
        {
            throw new MatrixProtocolException("invalid-frame-length");
        }
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, checked((uint)payload.Length));
        payload.CopyTo(frame, 4);
        await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<MatrixEnvelope> ReadAsync(
        Stream stream,
        int maxFrameBytes,
        CancellationToken cancellationToken)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (length == 0 || length > maxFrameBytes)
        {
            throw new MatrixProtocolException("invalid-frame-length");
        }
        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<MatrixEnvelope>(payload, JsonOptions)
                ?? throw new MatrixProtocolException("empty-envelope");
        }
        catch (JsonException error)
        {
            throw new MatrixProtocolException("invalid-json", error);
        }
    }
}

internal sealed record MatrixEnvelope(
    string Version,
    string Kind,
    string? Role,
    string MessageId,
    string? CorrelationId,
    string SourceTime,
    JsonElement Body);

internal sealed class MatrixProtocolException : Exception
{
    internal MatrixProtocolException(string code, Exception? innerException = null)
        : base(code, innerException) => Code = code;

    internal string Code { get; }
}
