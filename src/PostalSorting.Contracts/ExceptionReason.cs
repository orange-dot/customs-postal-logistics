namespace CustomsPostalLogistics.PostalSorting.Contracts;

public enum ExceptionReason
{
    None,
    NoRead,
    Ambiguous,
    TimedOut,
    IdentityMismatch,
    UnknownRoutingCode,
    MissingPlan,
    ExpiredPlan,
    RevokedPlan,
    TopologyMismatch,
    ControllerRejection,
    ControllerFault,
    FullChute,
    OccupancyMismatch,
    WrongRoute,
    PlantFault,
}
