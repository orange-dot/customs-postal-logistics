using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.Shared.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record PostalAdmissionFacts(
    HandlingCaseId HandlingCaseId,
    TransitId TransitId,
    PostalItemIdentifier PostalIdentifier,
    bool HandlingCaseExists,
    bool ReleasedHandoffConfirmed,
    bool PostalSurfaceOccupancyCoherent,
    int PostalSurfaceOccupantCount,
    TransitId? PostalSurfaceOccupant,
    bool ActiveRestriction,
    bool ControllerSlotReady,
    long SourceAggregateRevision);
