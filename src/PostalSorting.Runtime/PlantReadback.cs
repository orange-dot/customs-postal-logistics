using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.Shared.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record PlantReadback(
    HandlingCaseId ExpectedHandlingCaseId,
    TransitId ExpectedTransitId,
    PostalSortCaseId PostalSortCaseId,
    RouteIntentId RouteIntentId,
    long CaseRevision,
    long OwnerEpoch,
    long CommandSequence,
    Guid EffectId,
    string EffectHash,
    string PayloadHash,
    string ContractProfileId,
    int ContractProfileVersion,
    string ContractProfileDigest,
    ulong PlantDeviceEpoch,
    ulong CommandPlantDeviceEpoch,
    ulong SnapshotSequence,
    ulong CommandSnapshotSequence,
    int DerivedOccupantCount,
    TransitId? DerivedOccupant,
    PhysicalSortPort ExpectedPort,
    PhysicalSortPort ObservedPort,
    bool PlannedRouteConfirmation,
    bool ExceptionRouteConfirmation,
    bool WrongRoute,
    bool FullChute,
    bool OccupancyMismatch,
    bool PlantFault);
