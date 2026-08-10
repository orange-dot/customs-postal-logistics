using CustomsPostalLogistics.LineHandling.Runtime;

namespace CenterRuntime.Host;

public sealed class CenterRuntimeWorker(LineController controller) : BackgroundService
{
    public bool IsOperational => controller.CurrentState switch
    {
        ReadyLine => true,
        ExecutingMovement => true,
        UninitializedLine => false,
        ReconcilingLine => false,
        StoppedLine => false,
        null => false,
    };

    public string StateName => controller.CurrentState switch
    {
        ReadyLine => "ready",
        ExecutingMovement => "executing",
        UninitializedLine => "uninitialized",
        ReconcilingLine => "reconciling",
        StoppedLine => "stopped",
        null => "invalid-default",
    };

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        controller.RunAsync(stoppingToken);
}
