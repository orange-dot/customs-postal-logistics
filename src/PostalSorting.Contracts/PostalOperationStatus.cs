namespace CustomsPostalLogistics.PostalSorting.Contracts;

public enum PostalOperationStatus
{
    NotSeen,
    Accepted,
    Rejected,
    Faulted,
    Cleared,
    Conflict,
    Unknown,
}
