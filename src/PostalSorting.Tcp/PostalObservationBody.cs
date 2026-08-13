using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Tcp;

public sealed record PostalObservationBody(
    ReadObservationId ObservationId,
    PostalOperationId? OperationId,
    PostalOperationStatus? OperationStatus,
    RecognitionOutcome? RecognitionOutcome,
    string? PostalIdentifier,
    PostalRoutingCode? RoutingCode,
    PhysicalSortPort? AcceptedPort,
    bool ControllerReady,
    bool ControllerFault,
    bool FullChute);
