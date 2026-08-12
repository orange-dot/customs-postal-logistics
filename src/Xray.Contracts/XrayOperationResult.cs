namespace CustomsPostalLogistics.Xray.Contracts;

public sealed record XrayOperationResult(
    XrayOperationId OperationId,
    string? PayloadHash,
    long DeviceEpoch,
    long LineOwnerEpoch,
    XrayOperationKind? OperationKind,
    XrayOperationStatus Status,
    string? Code);
