using System.Text.Json;
using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Tcp;

public static class PostalTcpMapper
{
    public static PostalRouteCommandBody ToRouteCommand(PostalTcpEnvelope envelope)
    {
        if (envelope.MessageKind is not (PostalMessageKind.PreparePostalRoute or PostalMessageKind.ClearPostalRoute))
        {
            throw new PostalProtocolException("message-kind-is-not-route-command");
        }
        RequireProperties(envelope.Body,
            "postalSortCaseId", "routeIntentId", "caseRevision", "physicalPort", "exceptionRoute");
        return new PostalRouteCommandBody(
            new PostalSortCaseId(envelope.Body.GetProperty("postalSortCaseId").GetGuid()),
            new RouteIntentId(envelope.Body.GetProperty("routeIntentId").GetGuid()),
            envelope.Body.GetProperty("caseRevision").GetInt64(),
            new PhysicalSortPort(envelope.Body.GetProperty("physicalPort").GetUInt16()),
            envelope.Body.GetProperty("exceptionRoute").GetBoolean());
    }

    public static PostalStatusBody ToStatus(PostalTcpEnvelope envelope)
    {
        if (envelope.MessageKind != PostalMessageKind.PostalOperationStatus)
        {
            throw new PostalProtocolException("message-kind-is-not-operation-status");
        }
        RequireProperties(envelope.Body, "status", "detail", "appliedDeviceEpoch", "appliedSourceSequence");
        if (!Enum.TryParse<PostalOperationStatus>(envelope.Body.GetProperty("status").GetString(), out var status) ||
            !Enum.IsDefined(status))
        {
            throw new PostalProtocolException("unknown-operation-status");
        }
        return new PostalStatusBody(
            status,
            envelope.Body.GetProperty("detail").GetString() ?? string.Empty,
            envelope.Body.GetProperty("appliedDeviceEpoch").GetUInt64(),
            envelope.Body.GetProperty("appliedSourceSequence").GetUInt64());
    }

    public static PostalSubscribeBody ToSubscribe(PostalTcpEnvelope envelope)
    {
        if (envelope.MessageKind != PostalMessageKind.SubscribeObservations)
        {
            throw new PostalProtocolException("message-kind-is-not-subscribe");
        }
        RequireProperties(envelope.Body, "lastAppliedDeviceEpoch", "lastAppliedSourceSequence");
        return new PostalSubscribeBody(
            envelope.Body.GetProperty("lastAppliedDeviceEpoch").GetUInt64(),
            envelope.Body.GetProperty("lastAppliedSourceSequence").GetUInt64());
    }

    public static PostalObservationBody ToObservation(PostalTcpEnvelope envelope)
    {
        if (envelope.MessageKind != PostalMessageKind.PostalObservation)
        {
            throw new PostalProtocolException("message-kind-is-not-observation");
        }
        RequireProperties(
            envelope.Body,
            "observationId",
            "operationId",
            "operationStatus",
            "recognitionOutcome",
            "postalIdentifier",
            "routingCode",
            "acceptedPort",
            "controllerReady",
            "controllerFault",
            "fullChute");
        var outcome = ParseOptionalEnum<RecognitionOutcome>(envelope.Body, "recognitionOutcome");
        var operationStatus = ParseOptionalEnum<PostalOperationStatus>(envelope.Body, "operationStatus");
        return new PostalObservationBody(
            new ReadObservationId(envelope.Body.GetProperty("observationId").GetGuid()),
            OptionalString(envelope.Body, "operationId") is { } operationId
                ? new PostalOperationId(operationId)
                : null,
            operationStatus,
            outcome,
            OptionalString(envelope.Body, "postalIdentifier"),
            OptionalString(envelope.Body, "routingCode") is { } routingCode
                ? new PostalRoutingCode(routingCode)
                : null,
            envelope.Body.GetProperty("acceptedPort").ValueKind == JsonValueKind.Null
                ? null
                : new PhysicalSortPort(envelope.Body.GetProperty("acceptedPort").GetUInt16()),
            envelope.Body.GetProperty("controllerReady").GetBoolean(),
            envelope.Body.GetProperty("controllerFault").GetBoolean(),
            envelope.Body.GetProperty("fullChute").GetBoolean());
    }

    private static T? ParseOptionalEnum<T>(JsonElement value, string propertyName)
        where T : struct, Enum
    {
        var text = OptionalString(value, propertyName);
        if (text is null)
        {
            return null;
        }
        if (!Enum.TryParse<T>(text, out var parsed) || !Enum.IsDefined(parsed))
        {
            throw new PostalProtocolException($"unknown-{propertyName}");
        }
        return parsed;
    }

    private static string? OptionalString(JsonElement value, string propertyName)
    {
        var property = value.GetProperty(propertyName);
        return property.ValueKind == JsonValueKind.Null ? null : property.GetString();
    }

    private static void RequireProperties(JsonElement value, params string[] expected)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new PostalProtocolException("body-must-be-object");
        }
        var actual = value.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        if (actual.Count != expected.Length || expected.Any(name => !actual.Contains(name)))
        {
            throw new PostalProtocolException("body-properties-invalid");
        }
    }
}
