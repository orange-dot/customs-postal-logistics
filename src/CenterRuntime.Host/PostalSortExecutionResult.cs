namespace CenterRuntime.Host;

public sealed record PostalSortExecutionResult(
    bool Accepted,
    string Code,
    Guid? PostalSortCaseId,
    string? RecognitionOutcome,
    string? ExceptionReason,
    string? RouteProgress,
    string? PhysicalOutcome,
    string? PinnedPlanKey,
    string? PinnedPlanChecksum,
    string? LogicalDestination,
    ushort? ExpectedPort,
    ushort? ObservedPort,
    bool ControllerSlotReady,
    bool RetrievalRequired);
