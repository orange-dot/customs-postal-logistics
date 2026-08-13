using System.Collections.Immutable;

namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record PostalTransition(
    PostalSortCase Snapshot,
    ImmutableArray<PostalDomainEvent> Events,
    ImmutableArray<PostalPhysicalEffect> PhysicalEffects);
