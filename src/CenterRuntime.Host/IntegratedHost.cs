using CenterRuntime.Postgres;
using CustomsPostalLogistics.LineHandling.Modbus;
using CustomsPostalLogistics.Xray.MatrixTcp;
using Microsoft.EntityFrameworkCore;

namespace CenterRuntime.Host;

public static class IntegratedHost
{
    public static async Task<int> RunAsync(string[] args)
    {
        IntegratedCenterProfile profile;
        try
        {
            profile = IntegratedCenterProfile.LoadFromEnvironment();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Integrated Center Runtime configuration rejected: {error.Message}");
            return 2;
        }

        var builder = WebApplication.CreateSlimBuilder(args);
        builder.WebHost.UseUrls(profile.ListenUrl);
        builder.Services.AddSingleton(profile);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddCenterRuntimePostgres(profile.PostgresConnectionString);
        builder.Services.AddSingleton(new IntegratedModbusOptions(
            profile.ModbusHost,
            profile.ModbusPort,
            profile.ModbusUnitId,
            profile.OperationTimeout));
        builder.Services.AddSingleton<IntegratedModbusClient>();
        builder.Services.AddSingleton(provider => new RegistrationClient(new HttpClient
        {
            BaseAddress = profile.RegistrationBaseAddress,
            Timeout = profile.OperationTimeout,
        }));
        builder.Services.AddSingleton(provider => new CustomsClient(
            new HttpClient { BaseAddress = profile.CustomsBaseAddress, Timeout = profile.OperationTimeout },
            new CustomsClientOptions("center-runtime-reader", profile.CustomsReaderCredential)));
        builder.Services.AddSingleton(provider => new MatrixTcpClient(
            new MatrixTcpOptions(
                profile.MatrixHost,
                profile.MatrixPort,
                MatrixSubscriptionRole.Decisions,
                4096,
                profile.OperationTimeout),
            provider.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(provider => new MatrixEvidenceReader(new MatrixTcpClient(
            new MatrixTcpOptions(
                profile.MatrixHost,
                profile.MatrixPort,
                MatrixSubscriptionRole.Evidence,
                4096,
                profile.OperationTimeout),
            provider.GetRequiredService<TimeProvider>())));
        builder.Services.AddSingleton<IntegratedCenterRuntimeWorker>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<IntegratedCenterRuntimeWorker>());

        var app = builder.Build();
        app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
        app.MapGet("/health/ready", (IntegratedCenterRuntimeWorker worker) =>
            worker.BusinessReady
                ? Results.Ok(worker.Health)
                : Results.Json(worker.Health, statusCode: 503));
        app.MapPost("/simulation/v2/transits", async (
            IntegratedTransitRequest request,
            IntegratedCenterRuntimeWorker worker,
            CancellationToken cancellationToken) =>
        {
            var accepted = await worker.TrackTransitAsync(request, cancellationToken).ConfigureAwait(false);
            return accepted ? Results.Accepted() : Results.Conflict();
        });
        await app.RunAsync().ConfigureAwait(false);
        return 0;
    }
}

public sealed class MatrixEvidenceReader(MatrixTcpClient client) : IAsyncDisposable
{
    public MatrixTcpClient Client { get; } = client;

    public ValueTask DisposeAsync() => Client.DisposeAsync();
}

public sealed record IntegratedTransitRequest(
    string TransitId,
    Guid? HandlingCaseId,
    string? PostalScheme,
    string? PostalValue,
    string Location,
    string Route);
