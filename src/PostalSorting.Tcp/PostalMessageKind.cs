namespace CustomsPostalLogistics.PostalSorting.Tcp;

public enum PostalMessageKind
{
    PreparePostalRoute,
    ClearPostalRoute,
    GetPostalOperationStatus,
    PostalOperationStatus,
    SubscribeObservations,
    PostalObservation,
    ObservationHistoryUnavailable,
    ProtocolError,
}
