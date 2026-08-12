namespace CustomsPostalLogistics.LineHandling.Runtime;

public union TransitionCommitOutcome(
    TransitionCommitted,
    TransitionRevisionConflict,
    TransitionOwnershipLost);

public sealed record TransitionCommitted(long NewRevision);

public sealed record TransitionRevisionConflict;

public sealed record TransitionOwnershipLost;
