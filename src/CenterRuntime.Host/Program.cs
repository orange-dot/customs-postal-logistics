using CenterRuntime.Host;
using CustomsPostalLogistics.LineHandling.Modbus;
using CustomsPostalLogistics.LineHandling.Runtime;

if (args is ["healthcheck", "--url", var healthUrl])
{
    using var healthClient = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
    try
    {
        using var response = await healthClient.GetAsync(healthUrl);
        return response.IsSuccessStatusCode ? 0 : 1;
    }
    catch (HttpRequestException)
    {
        return 1;
    }
    catch (TaskCanceledException)
    {
        return 1;
    }
}

if (Environment.GetEnvironmentVariable("CPL_CENTER_PROFILE") is
    IntegratedCenterProfile.ProfileId or IntegratedCenterProfile.PostalProfileId)
{
    return await IntegratedHost.RunAsync(args);
}

CenterProfile profile;
try
{
    profile = CenterProfile.LoadFromEnvironment();
}
catch (Exception error) when (error is ArgumentException or InvalidOperationException)
{
    Console.Error.WriteLine($"Center Runtime configuration rejected: {error.Message}");
    return 2;
}

var builder = WebApplication.CreateSlimBuilder(args);
builder.WebHost.UseUrls(profile.ListenUrl);
builder.Services.AddSingleton(profile);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(LineControlOptions.SyntheticSlice1);
builder.Services.AddSingleton(provider => new ModbusTcpFieldIo(
    new ModbusTcpOptions(
        profile.ModbusHost,
        profile.ModbusPort,
        profile.ModbusUnitId,
        profile.OperationTimeout),
    provider.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<IConveyorFieldIo>(provider =>
    provider.GetRequiredService<ModbusTcpFieldIo>());
builder.Services.AddSingleton<ILineSnapshotStore>(_ =>
    new FileLineSnapshotStore(profile.StatePath));
builder.Services.AddSingleton<ILineEventSink>(_ =>
    new NdjsonLineEventSink(profile.ComponentTimelinePath, profile.SimulationRunId));
builder.Services.AddSingleton<LineController>();
builder.Services.AddSingleton<ILineHandlingPort>(provider =>
    provider.GetRequiredService<LineController>());
builder.Services.AddSingleton<CenterRuntimeWorker>();
builder.Services.AddHostedService(provider =>
    provider.GetRequiredService<CenterRuntimeWorker>());

var app = builder.Build();
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", (CenterRuntimeWorker worker) =>
    worker.IsOperational
        ? Results.Ok(new { status = "ready", line = "operational" })
        : Results.Json(new { status = "not-ready", line = worker.StateName }, statusCode: 503));

if (profile.Environment == CenterEnvironment.Simulation)
{
    var simulation = app.MapGroup("/simulation")
        .AddEndpointFilter(new SimulationControlEndpointFilter(profile.SimulationControlToken));
    simulation.MapPost("/v1/movements", (
        MovementIntentRequest request,
        ILineHandlingPort lineHandling,
        TimeProvider timeProvider) => SimulationMovementEndpoint.Submit(
            request,
            lineHandling,
            timeProvider.GetUtcNow()));
}

await app.RunAsync();
return 0;
