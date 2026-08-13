namespace CustomsPostalLogistics.PostalSorting.Contracts;

public enum RouteProgress
{
    NotSelected,
    ExceptionSelected,
    PreparePending,
    Prepared,
    PhysicalEffectPending,
    DispatchAuthorized,
    AwaitingReadback,
    ControllerClearPending,
    ControllerCleared,
}
