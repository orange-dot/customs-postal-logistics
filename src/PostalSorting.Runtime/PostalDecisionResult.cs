namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record PostalDecisionResult(
    bool Accepted,
    string Code,
    PostalSortCase? Case,
    PostalTransition? Transition);
