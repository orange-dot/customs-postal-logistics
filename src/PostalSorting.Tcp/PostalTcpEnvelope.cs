using System.Text.Json;
using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Tcp;

public sealed record PostalTcpEnvelope(
    string ContractVersion,
    PostalMessageKind MessageKind,
    string RequestMessageId,
    string? ResponseCorrelationId,
    PostalOperationId? TargetOperationId,
    long OwnerEpoch,
    ulong PostalDeviceEpoch,
    ulong SourceSequence,
    DateTimeOffset SourceTime,
    string CanonicalPayloadHash,
    JsonElement Body);
