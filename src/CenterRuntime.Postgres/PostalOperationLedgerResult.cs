using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CenterRuntime.Postgres;

public sealed record PostalOperationLedgerResult(
    PostalOperationDisposition Disposition,
    PostalOperationStatus Status,
    ulong PostalDeviceEpoch,
    string Detail);
