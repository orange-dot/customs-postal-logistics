namespace CustomsPostalLogistics.Xray.Contracts;

public enum XrayOperationStatus
{
    Accepted,
    Completed,
    NotSeen,
    OperationConflict,
    OperationUnknownAfterRestart,
    DeviceBusy,
    DeviceFault,
    ReturnReady,
    StaleOwnerEpoch,
}
