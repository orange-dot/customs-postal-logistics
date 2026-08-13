using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Tcp;

public sealed record PostalStatusBody(
    PostalOperationStatus Status,
    string Detail,
    ulong AppliedDeviceEpoch,
    ulong AppliedSourceSequence);
