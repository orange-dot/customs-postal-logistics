namespace CustomsPostalLogistics.LineHandling.Contracts;

public sealed record PhysicalEvent(
    string EventId,
    string Kind,
    string SubjectId,
    long Sequence,
    DateTimeOffset OccurredAt);
