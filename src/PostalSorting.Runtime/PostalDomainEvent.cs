namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record PostalDomainEvent(string Kind, string Payload, DateTimeOffset OccurredAt);
