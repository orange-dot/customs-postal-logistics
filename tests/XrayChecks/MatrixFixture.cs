using System.Buffers.Binary;
using System.Text.Json;

namespace XrayChecks;

internal static class MatrixFixture
{
    internal static byte[] Frame(object envelope)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(envelope, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, checked((uint)payload.Length));
        payload.CopyTo(frame, 4);
        return frame;
    }

    internal static async Task<JsonDocument> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, cancellationToken);
        var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(prefix));
        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken);
        return JsonDocument.Parse(payload);
    }
}
