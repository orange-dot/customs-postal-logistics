using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.Shared.Contracts;

namespace CenterRuntime.Host;

public sealed record PostalLineAdmissionCommand(
    PostalSortCaseId PostalSortCaseId,
    RouteIntentId RouteIntentId,
    TransitId TransitId,
    HandlingCaseId HandlingCaseId,
    PostalItemIdentifier PostalIdentifier,
    bool ControllerSlotReady);
