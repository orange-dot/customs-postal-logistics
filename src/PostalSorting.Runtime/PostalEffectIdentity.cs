namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record PostalEffectIdentity(
    Guid EffectId,
    string PayloadHash,
    long OwnerEpoch,
    long CommandSequence,
    string ContractProfileId,
    int ContractProfileVersion,
    string ContractProfileDigest,
    long ExpectedSnapshotRevision);
