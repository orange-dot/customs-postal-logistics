using CustomsPostalLogistics.LineHandling.Runtime;

namespace CenterRuntime.Host;

public sealed class CenterRuntimeWorker(LineController controller) : BackgroundService
{
    public bool IsOperational => controller.RuntimeStatus switch
    {
        LineRuntimeOperational => IsOperationalState(controller.CurrentState),
        LineRuntimeStarting => false,
        LineRuntimeFaulted => false,
        null => false,
    };

    public string StateName => controller.RuntimeStatus switch
    {
        LineRuntimeOperational => StateNameOf(controller.CurrentState),
        LineRuntimeStarting => "starting",
        LineRuntimeFaulted(var code) => $"faulted:{code}",
        null => "invalid-default-runtime-status",
    };

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        controller.RunAsync(stoppingToken);

    private static bool IsOperationalState(LineState state) => state switch
    {
        ReadyLine => true,
        ExecutingMovement => true,
        UninitializedLine => false,
        ReconcilingLine => false,
        StoppedLine => false,
        null => false,
    };

    private static string StateNameOf(LineState state) => state switch
    {
        ReadyLine => "ready",
        ExecutingMovement => "executing",
        UninitializedLine => "uninitialized",
        ReconcilingLine => "reconciling",
        StoppedLine => "stopped",
        null => "invalid-default-line-state",
    };
}
