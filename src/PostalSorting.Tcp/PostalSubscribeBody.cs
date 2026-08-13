namespace CustomsPostalLogistics.PostalSorting.Tcp;

public sealed record PostalSubscribeBody(
    ulong LastAppliedDeviceEpoch,
    ulong LastAppliedSourceSequence);
