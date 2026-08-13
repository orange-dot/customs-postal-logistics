using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Modbus;

public sealed record IntegratedPostalSnapshot(
    ulong PlantDeviceEpoch,
    ulong SnapshotSequence,
    int PostalOccupancyCount,
    LinePostalDestination? ObservedDestination,
    bool PlannedRouteConfirmation,
    bool ExceptionRouteConfirmation,
    bool WrongRoute,
    bool FullChute,
    bool OccupancyMismatch,
    bool PlantFault);
