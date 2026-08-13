using System.Collections.Immutable;

namespace CustomsPostalLogistics.PostalSorting.Contracts;

public sealed record SortPlanDocument(
    int SchemaVersion,
    string CenterProfileId,
    string TopologyDigest,
    SortPlanId PlanId,
    SortPlanVersion PlanVersion,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset ExpiresAt,
    ImmutableArray<SortPlanEntryDocument> Entries);
