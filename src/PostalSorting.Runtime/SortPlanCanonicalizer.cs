using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Runtime;

public static class SortPlanCanonicalizer
{
    private static readonly string[] RootProperties =
    [
        "schemaVersion",
        "centerProfileId",
        "topologyDigest",
        "planId",
        "planVersion",
        "effectiveFrom",
        "expiresAt",
        "entries",
    ];

    private static readonly string[] EntryProperties =
    [
        "routingCode",
        "logicalDestination",
        "physicalPort",
    ];

    public static SortPlanCanonicalForm ParseAndCanonicalize(ReadOnlySpan<byte> utf8Json)
    {
        RejectDuplicateProperties(utf8Json);
        using var json = JsonDocument.Parse(utf8Json.ToArray(), new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
        });
        var root = json.RootElement;
        RequireObjectProperties(root, RootProperties);
        var entriesElement = root.GetProperty("entries");
        if (entriesElement.ValueKind != JsonValueKind.Array || entriesElement.GetArrayLength() == 0)
        {
            throw new FormatException("Sort plan entries must be a non-empty array.");
        }

        var entries = entriesElement.EnumerateArray().Select(entry =>
        {
            RequireObjectProperties(entry, EntryProperties);
            return new SortPlanEntryDocument(
                new PostalRoutingCode(RequiredString(entry, "routingCode")),
                new LogicalSortDestination(RequiredString(entry, "logicalDestination")),
                new PhysicalSortPort(entry.GetProperty("physicalPort").GetUInt16()));
        }).OrderBy(entry => entry.RoutingCode.Value, StringComparer.Ordinal).ToImmutableArray();
        if (entries.Select(entry => entry.RoutingCode).Distinct().Count() != entries.Length)
        {
            throw new FormatException("Sort plan contains a duplicate canonical routing code.");
        }

        var effectiveFrom = RequiredUtc(root, "effectiveFrom");
        var expiresAt = RequiredUtc(root, "expiresAt");
        if (effectiveFrom >= expiresAt)
        {
            throw new FormatException("Sort plan interval must be non-empty.");
        }
        var document = new SortPlanDocument(
            root.GetProperty("schemaVersion").GetInt32(),
            Normalize(RequiredString(root, "centerProfileId")),
            Normalize(RequiredString(root, "topologyDigest")).ToLowerInvariant(),
            new SortPlanId(RequiredString(root, "planId")),
            new SortPlanVersion(RequiredString(root, "planVersion")),
            effectiveFrom,
            expiresAt,
            entries);
        if (document.SchemaVersion != 1)
        {
            throw new FormatException("Unsupported sort plan schema version.");
        }

        var canonical = WriteCanonical(document);
        var checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        return new SortPlanCanonicalForm(document, canonical, checksum);
    }

    public static string WriteCanonical(SortPlanDocument document)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", document.SchemaVersion);
            writer.WriteString("centerProfileId", Normalize(document.CenterProfileId));
            writer.WriteString("topologyDigest", Normalize(document.TopologyDigest).ToLowerInvariant());
            writer.WriteString("planId", document.PlanId.Value);
            writer.WriteString("planVersion", document.PlanVersion.Value);
            writer.WriteString("effectiveFrom", UtcRoundTrip(document.EffectiveFrom));
            writer.WriteString("expiresAt", UtcRoundTrip(document.ExpiresAt));
            writer.WriteStartArray("entries");
            foreach (var entry in document.Entries.OrderBy(item => item.RoutingCode.Value, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("routingCode", entry.RoutingCode.Value);
                writer.WriteString("logicalDestination", entry.LogicalDestination.Value);
                writer.WriteNumber("physicalPort", entry.PhysicalPort.Value);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void RejectDuplicateProperties(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
        });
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
                var name = reader.GetString() ?? throw new FormatException("JSON property name cannot be null.");
                if (propertySets.Count == 0 || !propertySets.Peek().Add(name))
                {
                    throw new FormatException($"Duplicate JSON property: {name}.");
                }
            }
        }
    }

    private static void RequireObjectProperties(JsonElement value, IReadOnlyCollection<string> expected)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("Expected a JSON object.");
        }
        var actual = value.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        if (actual.Count != expected.Count || expected.Any(name => !actual.Contains(name)))
        {
            throw new FormatException("JSON object has missing or unknown properties.");
        }
    }

    private static string RequiredString(JsonElement value, string propertyName)
    {
        var text = value.GetProperty(propertyName).GetString();
        return string.IsNullOrWhiteSpace(text)
            ? throw new FormatException($"{propertyName} is required.")
            : text;
    }

    private static DateTimeOffset RequiredUtc(JsonElement value, string propertyName)
    {
        var text = RequiredString(value, propertyName);
        if (!DateTimeOffset.TryParseExact(
                text,
                "O",
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var timestamp) || timestamp.Offset != TimeSpan.Zero)
        {
            throw new FormatException($"{propertyName} must use a UTC round-trip timestamp.");
        }
        return timestamp;
    }

    private static string Normalize(string value) => value.Trim().Normalize(NormalizationForm.FormC);

    private static string UtcRoundTrip(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
}
