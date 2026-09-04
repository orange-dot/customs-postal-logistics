using CenterRuntime.Postgres;
using CustomsPostalLogistics.LineHandling.Modbus;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.Shared.Contracts;
using CustomsPostalLogistics.PostalSorting.Tcp;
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
        builder.Services.AddSingleton(new IntegratedModbusV3Options(
            profile.ModbusHost,
            profile.ModbusPort,
            profile.OperationTimeout));
        builder.Services.AddSingleton<IntegratedModbusV3Client>();
        builder.Services.AddSingleton(new PostalTcpOptions(
            profile.PostalHost,
            profile.PostalPort,
            profile.OperationTimeout));
        builder.Services.AddSingleton<PostalTcpClient>();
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
        builder.Services.AddSingleton<PostalSortingCoordinator>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<PostalSortingCoordinator>());

        var app = builder.Build();
        app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
        app.MapGet("/health/ready", (
            IntegratedCenterRuntimeWorker worker,
            PostalSortingCoordinator postal) =>
        {
            var ready = worker.BusinessReady && (!profile.PostalSortingEnabled || postal.Health.BusinessReady);
            var value = new { line = worker.Health, postal = postal.Health };
            return ready ? Results.Ok(value) : Results.Json(value, statusCode: 503);
        });
        app.MapGet("/health/postal", (PostalSortingCoordinator postal) =>
            postal.Health.BusinessReady
                ? Results.Ok(postal.Health)
                : Results.Json(postal.Health, statusCode: 503));
        var simulation = app.MapGroup("/simulation")
            .AddEndpointFilter(new SimulationControlEndpointFilter(profile.SimulationControlToken));
        simulation.MapPost("/v2/transits", async (
            IntegratedTransitRequest request,
            IntegratedCenterRuntimeWorker worker,
            CancellationToken cancellationToken) =>
        {
            var accepted = await worker.TrackTransitAsync(request, cancellationToken).ConfigureAwait(false);
            return accepted ? Results.Accepted() : Results.Conflict();
        });
        if (profile.PostalSortingEnabled)
        {
            simulation.MapPost("/v3/released-handoffs", async (
                ReleasedHandoffSeedRequest request,
                IntegratedCenterRuntimeWorker worker,
                CancellationToken cancellationToken) =>
            {
                if (!request.TryCreateTransit(out var transit))
                {
                    return Results.BadRequest(new { code = "invalid-released-handoff" });
                }
                var accepted = await worker.SeedReleasedHandoffAsync(transit, cancellationToken).ConfigureAwait(false);
                return accepted ? Results.Accepted() : Results.Conflict();
            });
            simulation.MapPost("/v3/postal/sorts", async (
                PostalSortExecutionRequest request,
                PostalSortingCoordinator coordinator,
                CancellationToken cancellationToken) =>
            {
                var result = await coordinator.SortAsync(request, cancellationToken).ConfigureAwait(false);
                return result.Accepted ? Results.Ok(result) : Results.Json(result, statusCode: 409);
            });
            simulation.MapPost("/v3/postal/restrictions", async (
                PostalRestrictionRequest request,
                PostalSortingCoordinator coordinator,
                CancellationToken cancellationToken) =>
            {
                var result = await coordinator.ObserveRestrictionAsync(request, cancellationToken)
                    .ConfigureAwait(false);
                return result.Disposition is PostalCausalInboxDisposition.Accepted or PostalCausalInboxDisposition.Replay
                    ? Results.Ok(result)
                    : Results.Json(result, statusCode: 409);
            });
        }
        simulation.MapGet("/v2/state", (IntegratedCenterRuntimeWorker worker) =>
        {
            if (worker.CurrentSnapshot is not { } snapshot)
            {
                return Results.Json(new { status = "starting" }, statusCode: 503);
            }
            return Results.Ok(new
            {
                aggregateRevision = snapshot.AggregateRevision,
                lineMode = snapshot.Mode.ToString(),
                transits = snapshot.Transits.Values
                    .OrderBy(transit => transit.TransitId.Value, StringComparer.Ordinal)
                    .Select(transit => new
                    {
                        transitId = transit.TransitId.Value,
                        handlingCaseId = transit.HandlingCaseId?.Value,
                        xrayOwnership = transit.XrayOwnership.ToString(),
                        location = transit.Location,
                        customsDisposition = transit.CustomsDisposition.ToString(),
                        physicalOutcome = transit.PhysicalOutcome.ToString(),
                    }),
            });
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

public sealed record ReleasedHandoffSeedRequest(
    string TransitId,
    Guid HandlingCaseId,
    string PostalScheme,
    string PostalValue)
{
    public bool TryCreateTransit(out TransitState transit)
    {
        try
        {
            transit = new TransitState(
                new TransitId(TransitId),
                new HandlingCaseId(HandlingCaseId),
                new PostalItemIdentifier(PostalScheme, PostalValue),
                TransitRoute.ImportContinuation,
                "dp2",
                XrayOwnershipPhase.MainLineReturned,
                UpstreamDepartureConfirmed: true,
                XrayHandoffRecorded: true,
                XrayReturnReady: true,
                CustomsDisposition.ReleaseReady,
                CustomsEpisode: 1,
                PhysicalOutcome.None);
            return true;
        }
        catch (ArgumentException)
        {
            transit = null!;
            return false;
        }
    }
}
