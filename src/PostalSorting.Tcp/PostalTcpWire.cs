using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Tcp;

public static class PostalTcpWire
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly string[] EnvelopeProperties =
    [
        "contractVersion",
        "messageKind",
        "requestMessageId",
        "responseCorrelationId",
        "targetOperationId",
        "ownerEpoch",
        "postalDeviceEpoch",
        "sourceSequence",
        "sourceTime",
        "canonicalPayloadHash",
        "body",
    ];

    public static async Task<PostalTcpEnvelope> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var prefix = new byte[4];
        await ReadExactlyAsync(stream, prefix, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (length == 0)
        {
            throw new PostalProtocolException("zero-length-frame");
        }
        if (length > PostalTcpOptions.MaximumBodyBytes)
        {
            throw new PostalProtocolException("oversize-frame");
        }

        var body = new byte[length];
        await ReadExactlyAsync(stream, body, cancellationToken).ConfigureAwait(false);
        try
        {
            _ = StrictUtf8.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            throw new PostalProtocolException("invalid-utf8");
        }
        RejectDuplicateProperties(body);
        using var document = JsonDocument.Parse(body, new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
        });
        var root = document.RootElement;
        RequireEnvelopeProperties(root);
        var contractVersion = RequiredString(root, "contractVersion");
        if (!string.Equals(contractVersion, "postal-tcp-v1", StringComparison.Ordinal))
        {
            throw new PostalProtocolException("unsupported-contract-version");
        }
        if (!Enum.TryParse<PostalMessageKind>(RequiredString(root, "messageKind"), out var kind) ||
            !Enum.IsDefined(kind))
        {
            throw new PostalProtocolException("unknown-message-kind");
        }
        var payload = root.GetProperty("body").Clone();
        var hash = RequiredString(root, "canonicalPayloadHash");
        if (!string.Equals(hash, HashBody(payload), StringComparison.Ordinal))
        {
            throw new PostalProtocolException("payload-hash-mismatch");
        }
        return new PostalTcpEnvelope(
            contractVersion,
            kind,
            RequiredString(root, "requestMessageId"),
            OptionalString(root, "responseCorrelationId"),
            OptionalString(root, "targetOperationId") is { } operationId ? new PostalOperationId(operationId) : null,
            root.GetProperty("ownerEpoch").GetInt64(),
            root.GetProperty("postalDeviceEpoch").GetUInt64(),
            root.GetProperty("sourceSequence").GetUInt64(),
            ParseUtc(root, "sourceTime"),
            hash,
            payload);
    }

    public static async Task WriteAsync(
        Stream stream,
        PostalTcpEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var payloadHash = HashBody(envelope.Body);
        if (!string.Equals(payloadHash, envelope.CanonicalPayloadHash, StringComparison.Ordinal))
        {
            throw new PostalProtocolException("outgoing-payload-hash-mismatch");
        }
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("contractVersion", envelope.ContractVersion);
            writer.WriteString("messageKind", envelope.MessageKind.ToString());
            writer.WriteString("requestMessageId", envelope.RequestMessageId);
            if (envelope.ResponseCorrelationId is null)
            {
                writer.WriteNull("responseCorrelationId");
            }
            else
            {
                writer.WriteString("responseCorrelationId", envelope.ResponseCorrelationId);
            }
            if (envelope.TargetOperationId is null)
            {
                writer.WriteNull("targetOperationId");
            }
            else
            {
                writer.WriteString("targetOperationId", envelope.TargetOperationId.Value.Value);
            }
            writer.WriteNumber("ownerEpoch", envelope.OwnerEpoch);
            writer.WriteNumber("postalDeviceEpoch", envelope.PostalDeviceEpoch);
            writer.WriteNumber("sourceSequence", envelope.SourceSequence);
            writer.WriteString("sourceTime", UtcRoundTrip(envelope.SourceTime));
            writer.WriteString("canonicalPayloadHash", envelope.CanonicalPayloadHash);
            writer.WritePropertyName("body");
            envelope.Body.WriteTo(writer);
            writer.WriteEndObject();
        }
        if (buffer.WrittenCount is 0 or > PostalTcpOptions.MaximumBodyBytes)
        {
            throw new PostalProtocolException("outgoing-frame-size-invalid");
        }
        var prefix = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(prefix, checked((uint)buffer.WrittenCount));
        await stream.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(buffer.WrittenMemory, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static string HashBody(JsonElement body)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonicalElement(writer, body);
        }
        return Convert.ToHexString(SHA256.HashData(buffer.WrittenSpan)).ToLowerInvariant();
    }

    private static void WriteCanonicalElement(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject().OrderBy(item => item.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonicalElement(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    WriteCanonicalElement(writer, item);
                }
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(value.GetString());
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(value.GetRawText(), skipInputValidation: false);
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;
            case JsonValueKind.Undefined:
                throw new PostalProtocolException("undefined-json-value");
        }
    }

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                throw new PostalProtocolException(offset == 0 ? "peer-disconnected" : "stalled-or-truncated-body");
            }
            offset += count;
        }
    }

    private static void RejectDuplicateProperties(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json);
        var propertySets = new Stack<HashSet<string>>();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                propertySets.Push(new HashSet<string>(StringComparer.Ordinal));
            }
            else if (reader.TokenType == JsonTokenType.EndObject)
            {
                propertySets.Pop();
            }
            else if (reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString() ?? throw new PostalProtocolException("null-property-name");
                if (!propertySets.Peek().Add(name))
                {
                    throw new PostalProtocolException("duplicate-json-property");
                }
            }
        }
    }

    private static void RequireEnvelopeProperties(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new PostalProtocolException("envelope-must-be-object");
        }
        var names = root.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        if (names.Count != EnvelopeProperties.Length || EnvelopeProperties.Any(name => !names.Contains(name)))
        {
            throw new PostalProtocolException("envelope-properties-invalid");
        }
    }

    private static string RequiredString(JsonElement root, string propertyName)
    {
        var value = root.GetProperty(propertyName).GetString();
        return string.IsNullOrWhiteSpace(value)
            ? throw new PostalProtocolException($"{propertyName}-required")
            : value;
    }

    private static string? OptionalString(JsonElement root, string propertyName)
    {
        var property = root.GetProperty(propertyName);
        return property.ValueKind == JsonValueKind.Null ? null : property.GetString();
    }

    private static DateTimeOffset ParseUtc(JsonElement root, string propertyName)
    {
        var value = RequiredString(root, propertyName);
        if (!DateTimeOffset.TryParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed) ||
            parsed.Offset != TimeSpan.Zero)
        {
            throw new PostalProtocolException("source-time-not-utc-roundtrip");
        }
        return parsed;
    }

    private static string UtcRoundTrip(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
}
