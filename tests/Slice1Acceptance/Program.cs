using Slice1Acceptance;

try
{
    var arguments = AcceptanceArguments.Parse(args);
    var scenario = SliceScenario.Load(arguments.ScenarioPath);
    Directory.CreateDirectory(arguments.ArtifactsPath);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    if (arguments.Mode == "virtual")
    {
        await VirtualAcceptanceRunner.RunAsync(scenario, arguments, timeout.Token);
    }
    else
    {
        await DockerAcceptanceRunner.RunAsync(scenario, arguments, timeout.Token);
    }

    Console.WriteLine($"SIM-013 coordinator complete mode={arguments.Mode} run={arguments.RunId}");
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"SIM-013 coordinator failed: {error}");
    return 1;
}
