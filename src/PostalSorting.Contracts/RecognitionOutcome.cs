namespace CustomsPostalLogistics.PostalSorting.Contracts;

public enum RecognitionOutcome
{
    Pending,
    Recognized,
    NoRead,
    Ambiguous,
    TimedOut,
    IdentityMismatch,
}
