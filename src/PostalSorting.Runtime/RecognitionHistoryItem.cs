using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record RecognitionHistoryItem(
    ReadObservationId ObservationId,
    RecognitionOutcome Outcome,
    ExceptionReason ExceptionReason,
    ulong PostalDeviceEpoch,
    ulong SourceSequence,
    DateTimeOffset SourceTime);
