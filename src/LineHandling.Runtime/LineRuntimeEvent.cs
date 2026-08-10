using System.Collections.Immutable;
using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public sealed record LineRuntimeEvent(
    string Kind,
    CorrelationId CorrelationId,
    TransitId? TransitId,
    DateTimeOffset OccurredAt,
    ImmutableDictionary<string, string> Payload);
