namespace CenterRuntime.Host;

public sealed record PostalRestrictionRequest(
    Guid PostalSortCaseId,
    string MessageId,
    string RestrictionCode);
