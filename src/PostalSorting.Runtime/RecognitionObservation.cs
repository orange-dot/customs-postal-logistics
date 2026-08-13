using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.Shared.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record RecognitionObservation(
    ReadObservationId ObservationId,
    RecognitionOutcome Outcome,
    PostalItemIdentifier? ObservedIdentifier,
    PostalRoutingCode? RoutingCode,
    ulong PostalDeviceEpoch,
    ulong SourceSequence,
    DateTimeOffset SourceTime);
