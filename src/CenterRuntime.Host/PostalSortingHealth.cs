namespace CenterRuntime.Host;

public sealed record PostalSortingHealth(
    string Status,
    bool Enabled,
    bool ConnectionReady,
    bool PlanReady,
    bool ControllerSlotReady,
    bool BusinessReady);
