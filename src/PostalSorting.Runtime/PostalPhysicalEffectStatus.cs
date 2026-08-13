namespace CustomsPostalLogistics.PostalSorting.Runtime;

public enum PostalPhysicalEffectStatus
{
    Pending,
    Claimed,
    Written,
    DispatchUncertain,
    DeviceAcknowledged,
    PhysicallyObserved,
    Confirmed,
    Cancelled,
    ReconciliationRequired,
}
