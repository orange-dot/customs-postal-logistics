using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.Shared.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record PostalPhysicalEffect(
    Guid EffectId,
    string PayloadHash,
    PostalSortCaseId PostalSortCaseId,
    RouteIntentId RouteIntentId,
    HandlingCaseId HandlingCaseId,
    TransitId TransitId,
    long CaseRevision,
    long OwnerEpoch,
    long CommandSequence,
    string ContractProfileId,
    int ContractProfileVersion,
    string ContractProfileDigest,
    long ExpectedSnapshotRevision,
    PhysicalSortPort ExpectedPort,
    bool IsExceptionRoute,
    PostalPhysicalEffectStatus Status);
