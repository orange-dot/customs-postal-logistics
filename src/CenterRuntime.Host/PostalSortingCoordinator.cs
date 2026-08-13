using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using CenterRuntime.Postgres;
using CustomsPostalLogistics.LineHandling.Modbus;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;
using CustomsPostalLogistics.PostalSorting.Tcp;
using CustomsPostalLogistics.Shared.Contracts;

namespace CenterRuntime.Host;

public sealed class PostalSortingCoordinator : BackgroundService
{
    private readonly IntegratedCenterProfile _profile;
    private readonly TimeProvider _timeProvider;
    private readonly IntegratedCenterRuntimeWorker _lineWorker;
    private readonly SortPlanStore _plans;
    private readonly PostalSortCaseStore _cases;
    private readonly PostalMailboxStore _causalMailbox;
    private readonly PostalOperationStore _operations;
    private readonly PostalRestrictionStore _restrictions;
    private readonly PostalTcpClient _postal;
    private readonly IntegratedModbusV3Client _plant;
    private readonly Channel<PostalCoordinatorMessage> _mailbox;
    private volatile bool _connectionReady;
    private volatile bool _planReady;
    private volatile bool _controllerSlotReady = true;
    private volatile bool _businessReady;

    public PostalSortingCoordinator(
        IntegratedCenterProfile profile,
        TimeProvider timeProvider,
        IntegratedCenterRuntimeWorker lineWorker,
        SortPlanStore plans,
        PostalSortCaseStore cases,
        PostalMailboxStore causalMailbox,
        PostalOperationStore operations,
        PostalRestrictionStore restrictions,
        PostalTcpClient postal,
        IntegratedModbusV3Client plant)
    {
        _profile = profile;
        _timeProvider = timeProvider;
        _lineWorker = lineWorker;
        _plans = plans;
        _cases = cases;
        _causalMailbox = causalMailbox;
        _operations = operations;
        _restrictions = restrictions;
        _postal = postal;
        _plant = plant;
        _mailbox = Channel.CreateBounded<PostalCoordinatorMessage>(new BoundedChannelOptions(32)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false,
        });
    }

    public PostalSortingHealth Health => new(
        _businessReady ? "ready" : "not-ready",
        _profile.PostalSortingEnabled,
        _connectionReady,
        _planReady,
        _controllerSlotReady,
        _businessReady);

    public async Task<PostalSortExecutionResult> SortAsync(
        PostalSortExecutionRequest request,
        CancellationToken cancellationToken)
    {
        if (!_profile.PostalSortingEnabled)
        {
            return Rejected("postal-profile-disabled");
        }
        var completion = new TaskCompletionSource<PostalSortExecutionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await _mailbox.Writer.WriteAsync(new PostalSortRequested(request, completion), cancellationToken)
            .ConfigureAwait(false);
        return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<PostalRestrictionCommitResult> ObserveRestrictionAsync(
        PostalRestrictionRequest request,
        CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<PostalRestrictionCommitResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await _mailbox.Writer.WriteAsync(new PostalRestrictionRequested(request, completion), cancellationToken)
            .ConfigureAwait(false);
        return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_profile.PostalSortingEnabled)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken).ConfigureAwait(false);
            return;
        }

        await InitializeRecoveryPostureAsync(stoppingToken).ConfigureAwait(false);
        await foreach (var message in _mailbox.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            switch (message)
            {
                case PostalSortRequested(var request, var completion):
                    await CompleteSortAsync(request, completion, stoppingToken).ConfigureAwait(false);
                    break;
                case PostalRestrictionRequested(var request, var completion):
                    await CompleteRestrictionAsync(request, completion, stoppingToken).ConfigureAwait(false);
                    break;
                case null:
                    throw new InvalidOperationException("Postal mailbox received an invalid message.");
            }
        }
    }

    private async Task InitializeRecoveryPostureAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (_lineWorker.OwnerEpoch <= 0 && !cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), _timeProvider, cancellationToken)
                    .ConfigureAwait(false);
            }
            var occupied = await _cases.LoadControllerOccupiedAsync(_profile.LineId, cancellationToken)
                .ConfigureAwait(false);
            if (occupied.Count == 0)
            {
                _controllerSlotReady = true;
            }
            else
            {
                _controllerSlotReady = false;
                foreach (var sortCase in occupied.Where(item =>
                             item.RouteProgress is RouteProgress.Prepared or RouteProgress.ControllerClearPending &&
                             item.PhysicalOutcome != PostalPhysicalOutcome.ReconciliationRequired))
                {
                    var transition = PostalSortControl.RequireReconciliation(
                        sortCase,
                        "controller-state-unknown-after-runtime-restart",
                        _timeProvider.GetUtcNow());
                    await _cases.CommitAsync(sortCase.AggregateRevision, transition, _timeProvider.GetUtcNow(), cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            _planReady = await _plans.IsPublishedPlanReadyAsync(
                _profile.CenterProfileId,
                _profile.PostalTopologyDigest,
                _timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);
            var probeBody = JsonSerializer.SerializeToElement(new { });
            var probe = Envelope(
                PostalMessageKind.GetPostalOperationStatus,
                $"health-{Environment.ProcessId}",
                new PostalOperationId($"health-{Environment.ProcessId}"),
                _lineWorker.OwnerEpoch,
                0,
                0,
                probeBody);
            var response = await _postal.ExchangeAsync(probe, cancellationToken).ConfigureAwait(false);
            _ = PostalTcpMapper.ToStatus(response);
            _connectionReady = true;
            _ = await _plant.ReadPostalSnapshotAsync(cancellationToken).ConfigureAwait(false);
            _businessReady = _connectionReady && _planReady && _controllerSlotReady && _lineWorker.OwnerEpoch > 0;
        }
        catch (Exception error) when (error is InvalidOperationException or Npgsql.NpgsqlException)
        {
            _businessReady = false;
        }
    }

    private async Task CompleteSortAsync(
        PostalSortExecutionRequest request,
        TaskCompletionSource<PostalSortExecutionResult> completion,
        CancellationToken stoppingToken)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken,
                _lineWorker.LeaseLostToken);
            var result = await HandleSortAsync(request, linked.Token).ConfigureAwait(false);
            completion.TrySetResult(result);
        }
        catch (OperationCanceledException)
        {
            _businessReady = false;
            completion.TrySetResult(Rejected("owner-lease-lost-or-operation-cancelled"));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            InvalidOperationException or Npgsql.NpgsqlException or PostalProtocolException)
        {
            _connectionReady = false;
            _businessReady = false;
            completion.TrySetResult(Rejected($"infrastructure-failure:{error.GetType().Name}"));
        }
    }

    private async Task CompleteRestrictionAsync(
        PostalRestrictionRequest request,
        TaskCompletionSource<PostalRestrictionCommitResult> completion,
        CancellationToken cancellationToken)
    {
        try
        {
            var caseId = new PostalSortCaseId(request.PostalSortCaseId);
            var sortCase = await _cases.LoadAsync(caseId, cancellationToken).ConfigureAwait(false);
            if (sortCase is null)
            {
                completion.TrySetResult(new PostalRestrictionCommitResult(
                    PostalCausalInboxDisposition.CaseNotFound, 0, false, 0, "postal case not found"));
                return;
            }
            var canonical = Hash($"{request.MessageId}:{request.RestrictionCode}:{sortCase.Id.Value:D}:{sortCase.RouteIntentId.Value:D}:{sortCase.AggregateRevision}");
            var result = await _restrictions.ObserveAsync(
                new PostalCausalMessage(
                    request.MessageId,
                    canonical,
                    nameof(PostalRestrictionObserved),
                    checked(sortCase.AggregateRevision + 1),
                    sortCase.Id,
                    sortCase.RouteIntentId,
                    sortCase.AggregateRevision,
                    "{}"),
                request.RestrictionCode,
                _timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);
            if (result.RetrievalRequired || result.Disposition == PostalCausalInboxDisposition.Accepted)
            {
                _businessReady = false;
            }
            completion.TrySetResult(result);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Npgsql.NpgsqlException)
        {
            completion.TrySetResult(new PostalRestrictionCommitResult(
                PostalCausalInboxDisposition.Conflict, 0, false, 0, error.GetType().Name));
        }
    }

    private async Task<PostalSortExecutionResult> HandleSortAsync(
        PostalSortExecutionRequest request,
        CancellationToken cancellationToken)
    {
        if (_lineWorker.OwnerEpoch <= 0 || _lineWorker.CurrentSnapshot is not { } line)
        {
            return Rejected("line-owner-not-ready");
        }
        if (!TryInputs(request, out var inputs, out var inputCode))
        {
            return Rejected(inputCode);
        }
        var admission = await _lineWorker.AdmitPostalCaseAsync(
            new PostalLineAdmissionCommand(
                new PostalSortCaseId(request.PostalSortCaseId),
                new RouteIntentId(request.RouteIntentId),
                inputs.TransitId,
                inputs.HandlingCaseId,
                inputs.ExpectedIdentifier,
                _controllerSlotReady),
            cancellationToken).ConfigureAwait(false);
        if (!admission.Accepted || admission.Case is not { } sortCase)
        {
            return Rejected(admission.Code);
        }
        line = _lineWorker.CurrentSnapshot
            ?? throw new InvalidOperationException("Line snapshot disappeared after admission.");
        _controllerSlotReady = false;
        _businessReady = false;
        await RecordCausalAsync(
            nameof(ReleasedHandoffAdmitted),
            $"released-{sortCase.Id.Value:N}",
            sortCase,
            Math.Max(line.AggregateRevision, sortCase.AggregateRevision + 1),
            cancellationToken).ConfigureAwait(false);

        var routingCode = inputs.RoutingCode ?? new PostalRoutingCode("EXCEPTION");
        var resolved = await _plans.ResolveAsync(
            _profile.CenterProfileId,
            routingCode,
            _profile.PostalTopologyDigest,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        _planReady = resolved.PinnedPlan is not null;
        var selection = PostalSortControl.SelectRoute(
            sortCase,
            new RecognitionObservation(
                new ReadObservationId(request.ReadObservationId),
                inputs.Recognition,
                inputs.ObservedIdentifier,
                inputs.RoutingCode,
                request.PostalDeviceEpoch,
                request.SourceSequence,
                request.SourceTime == default ? _timeProvider.GetUtcNow() : request.SourceTime),
            new PostalPlanSelection(
                resolved.PinnedPlan,
                resolved.ExceptionPort,
                resolved.TopologyDigest,
                _timeProvider.GetUtcNow()),
            _timeProvider.GetUtcNow());
        if (!selection.Accepted || selection.Transition is null)
        {
            return Project(selection.Case ?? sortCase, selection.Code);
        }
        var selectedCase = await CommitAsync(sortCase, selection.Transition, cancellationToken).ConfigureAwait(false);
        if (selectedCase is null)
        {
            return Project(sortCase, "recognition-revision-conflict");
        }
        sortCase = selectedCase;

        sortCase = await PrepareControllerAsync(sortCase, cancellationToken).ConfigureAwait(false);
        if (sortCase.RouteProgress != RouteProgress.Prepared)
        {
            return Project(sortCase, "controller-not-prepared");
        }

        var lineBeforeClaim = _lineWorker.CurrentSnapshot
            ?? throw new InvalidOperationException("Line snapshot disappeared before effect claim.");
        var effectId = Guid.NewGuid();
        var commandSequence = checked(lineBeforeClaim.AggregateRevision + 1);
        var payloadHash = Hash($"{sortCase.Id.Value:D}:{sortCase.RouteIntentId.Value:D}:{sortCase.AggregateRevision + 1}:{sortCase.ExpectedPort!.Value.Value}:{sortCase.IsExceptionRoute}");
        var effectTransition = PostalSortControl.RequestPhysicalEffect(
            sortCase,
            new PostalEffectIdentity(
                effectId,
                payloadHash,
                _lineWorker.OwnerEpoch,
                commandSequence,
                IntegratedCenterProfile.PostalProfileId,
                3,
                _profile.ModbusContractDigest,
                lineBeforeClaim.LastCoherentSnapshot?.SourceRevision ?? lineBeforeClaim.AggregateRevision),
            _timeProvider.GetUtcNow());
        var effectCase = await CommitAsync(sortCase, effectTransition, cancellationToken).ConfigureAwait(false);
        if (effectCase is null)
        {
            return Project(sortCase, "physical-effect-revision-conflict");
        }
        sortCase = effectCase;
        var pendingEffect = effectTransition.PhysicalEffects.Single();
        await RecordCausalAsync(
            nameof(PostalRouteEffectRequested),
            $"effect-{pendingEffect.EffectId:N}",
            sortCase,
            checked(sortCase.AggregateRevision + 1),
            cancellationToken).ConfigureAwait(false);

        var authorization = await AuthorizeWithMailboxAsync(sortCase, pendingEffect, cancellationToken)
            .ConfigureAwait(false);
        if (authorization.Disposition != PostalAuthorizationDisposition.AuthorizedAndClaimed ||
            authorization.ClaimedEffect is not { } claimedEffect)
        {
            sortCase = await _cases.LoadAsync(sortCase.Id, cancellationToken).ConfigureAwait(false) ?? sortCase;
            return Project(sortCase, $"dispatch-{authorization.Disposition.ToString().ToLowerInvariant()}");
        }
        sortCase = await _cases.LoadAsync(sortCase.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Authorized postal case disappeared.");

        var commandSnapshot = await _plant.ReadPostalSnapshotAsync(cancellationToken).ConfigureAwait(false);
        var lineEffect = PostalPhysicalEffectMapper.ToLineEffect(claimedEffect);
        var dispatchStatus = PostalPhysicalEffectStatus.Written;
        try
        {
            await _plant.WritePostalCommandAsync(lineEffect, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or TimeoutException ||
            error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            dispatchStatus = PostalPhysicalEffectStatus.DispatchUncertain;
        }
        await _cases.AdvancePhysicalEffectAsync(
            claimedEffect.EffectId,
            claimedEffect.OwnerEpoch,
            PostalPhysicalEffectStatus.Claimed,
            dispatchStatus,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);

        IntegratedPostalAcknowledgement acknowledgement;
        try
        {
            acknowledgement = await _plant.ReadPostalAcknowledgementAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            var reconciliation = PostalSortControl.RequireReconciliation(
                sortCase,
                "plant-acknowledgement-unavailable",
                _timeProvider.GetUtcNow());
            sortCase = await CommitAsync(sortCase, reconciliation, cancellationToken).ConfigureAwait(false) ?? sortCase;
            return Project(sortCase, "plant-acknowledgement-unavailable");
        }
        var acknowledgementMatches = AcknowledgementMatches(acknowledgement, lineEffect);
        if (!acknowledgementMatches)
        {
            sortCase = sortCase with
            {
                ExceptionReason = acknowledgement.Status == IntegratedV3AcknowledgementStatus.Rejected
                    ? ExceptionReason.FullChute
                    : ExceptionReason.PlantFault,
            };
        }
        var acknowledgementTransition = PostalSortControl.RecordPlantAcknowledgement(
            sortCase,
            claimedEffect,
            acknowledgementMatches,
            new PhysicalSortPort(acknowledgement.AcceptedDestination.Port == 0
                ? claimedEffect.ExpectedPort.Value
                : acknowledgement.AcceptedDestination.Port),
            _timeProvider.GetUtcNow());
        var acknowledgedCase = await CommitAsync(sortCase, acknowledgementTransition, cancellationToken)
            .ConfigureAwait(false);
        if (acknowledgedCase is null)
        {
            return Project(sortCase, "plant-acknowledgement-revision-conflict");
        }
        sortCase = acknowledgedCase;
        if (!acknowledgementMatches)
        {
            await _cases.AdvancePhysicalEffectAsync(
                claimedEffect.EffectId,
                claimedEffect.OwnerEpoch,
                dispatchStatus,
                PostalPhysicalEffectStatus.ReconciliationRequired,
                _timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);
            return Project(sortCase, "plant-acknowledgement-mismatch");
        }
        await _cases.AdvancePhysicalEffectAsync(
            claimedEffect.EffectId,
            claimedEffect.OwnerEpoch,
            dispatchStatus,
            PostalPhysicalEffectStatus.DeviceAcknowledged,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);

        var plantSnapshot = await _plant.ReadPostalSnapshotAsync(cancellationToken).ConfigureAwait(false);
        var lineAfterClaim = _lineWorker.CurrentSnapshot
            ?? throw new InvalidOperationException("Line snapshot disappeared before plant correlation.");
        var derived = lineAfterClaim.SurfaceOccupancy.TryGetValue("dp2", out var derivedOccupants)
            ? derivedOccupants
            : [];
        var observedPort = plantSnapshot.ObservedDestination is { } observedDestination
            ? new PhysicalSortPort(observedDestination.Port)
            : claimedEffect.ExpectedPort;
        var readback = new PlantReadback(
            claimedEffect.HandlingCaseId,
            claimedEffect.TransitId,
            claimedEffect.PostalSortCaseId,
            claimedEffect.RouteIntentId,
            claimedEffect.CaseRevision,
            claimedEffect.OwnerEpoch,
            claimedEffect.CommandSequence,
            claimedEffect.EffectId,
            PostalSortControl.EffectHash(claimedEffect),
            claimedEffect.PayloadHash,
            claimedEffect.ContractProfileId,
            claimedEffect.ContractProfileVersion,
            claimedEffect.ContractProfileDigest,
            plantSnapshot.PlantDeviceEpoch,
            commandSnapshot.PlantDeviceEpoch,
            plantSnapshot.SnapshotSequence,
            commandSnapshot.SnapshotSequence,
            derived.Count,
            derived.Count == 1 ? derived.Single() : null,
            claimedEffect.ExpectedPort,
            observedPort,
            plantSnapshot.PlannedRouteConfirmation,
            plantSnapshot.ExceptionRouteConfirmation,
            plantSnapshot.WrongRoute,
            plantSnapshot.FullChute,
            plantSnapshot.OccupancyMismatch,
            plantSnapshot.PlantFault);
        var physicalTransition = PostalSortControl.ObservePhysicalReadback(
            sortCase,
            claimedEffect,
            readback,
            _timeProvider.GetUtcNow());
        var observedCase = await CommitAsync(sortCase, physicalTransition, cancellationToken).ConfigureAwait(false);
        if (observedCase is null)
        {
            return Project(sortCase, "plant-readback-revision-conflict");
        }
        sortCase = observedCase;
        if (sortCase.PhysicalOutcome == PostalPhysicalOutcome.ReconciliationRequired)
        {
            await _cases.AdvancePhysicalEffectAsync(
                claimedEffect.EffectId,
                claimedEffect.OwnerEpoch,
                PostalPhysicalEffectStatus.DeviceAcknowledged,
                PostalPhysicalEffectStatus.ReconciliationRequired,
                _timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);
            return Project(sortCase, "plant-readback-reconciliation");
        }
        await _cases.AdvancePhysicalEffectAsync(
            claimedEffect.EffectId,
            claimedEffect.OwnerEpoch,
            PostalPhysicalEffectStatus.DeviceAcknowledged,
            PostalPhysicalEffectStatus.PhysicallyObserved,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        await _cases.AdvancePhysicalEffectAsync(
            claimedEffect.EffectId,
            claimedEffect.OwnerEpoch,
            PostalPhysicalEffectStatus.PhysicallyObserved,
            PostalPhysicalEffectStatus.Confirmed,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        await RecordCausalAsync(
            nameof(PostalPhysicalOutcomeObserved),
            $"physical-{claimedEffect.EffectId:N}",
            sortCase,
            checked(sortCase.AggregateRevision + 1),
            cancellationToken).ConfigureAwait(false);

        var cleared = await DispatchControllerOperationAsync(
            sortCase,
            PostalOperationKind.ClearPostalRoute,
            cancellationToken).ConfigureAwait(false);
        if (cleared.Status != PostalOperationStatus.Cleared)
        {
            _businessReady = false;
            return Project(sortCase, "controller-clear-unconfirmed");
        }
        var clearTransition = PostalSortControl.RecordControllerCleared(
            sortCase,
            cleared.DeviceEpoch,
            cleared.SourceSequence,
            _timeProvider.GetUtcNow());
        var clearedCase = await CommitAsync(sortCase, clearTransition, cancellationToken).ConfigureAwait(false);
        if (clearedCase is null)
        {
            return Project(sortCase, "controller-clear-revision-conflict");
        }
        sortCase = clearedCase;
        _controllerSlotReady = true;
        _businessReady = _connectionReady && _lineWorker.OwnerEpoch > 0;
        return Project(sortCase, "physically-confirmed-and-cleared");
    }

    private async Task<PostalSortCase> PrepareControllerAsync(
        PostalSortCase initial,
        CancellationToken cancellationToken)
    {
        var sortCase = initial;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var result = await DispatchControllerOperationAsync(
                sortCase,
                PostalOperationKind.PreparePostalRoute,
                cancellationToken).ConfigureAwait(false);
            if (result.Status == PostalOperationStatus.Accepted)
            {
                var transition = PostalSortControl.RecordPrepareAccepted(
                    sortCase,
                    result.DeviceEpoch,
                    result.SourceSequence,
                    _timeProvider.GetUtcNow());
                return await CommitAsync(sortCase, transition, cancellationToken).ConfigureAwait(false) ?? sortCase;
            }
            if (result.Status is PostalOperationStatus.Rejected or PostalOperationStatus.Faulted)
            {
                var reason = result.Detail switch
                {
                    "full-chute" => ExceptionReason.FullChute,
                    "controller-fault" => ExceptionReason.ControllerFault,
                    "controller-rejection" or "controller-capacity-one" => ExceptionReason.ControllerRejection,
                    _ => ExceptionReason.ControllerFault,
                };
                var rejected = PostalSortControl.RecordPrepareRejected(sortCase, reason, _timeProvider.GetUtcNow());
                sortCase = await CommitAsync(sortCase, rejected, cancellationToken).ConfigureAwait(false) ?? sortCase;
                if (attempt == 0)
                {
                    var resolved = await _plans.ResolveAsync(
                        _profile.CenterProfileId,
                        new PostalRoutingCode("EXCEPTION"),
                        _profile.PostalTopologyDigest,
                        _timeProvider.GetUtcNow(),
                        cancellationToken).ConfigureAwait(false);
                    var selected = PostalSortControl.SelectExceptionAfterControllerFailure(
                        sortCase,
                        resolved.ExceptionPort,
                        reason,
                        _timeProvider.GetUtcNow());
                    sortCase = await CommitAsync(sortCase, selected, cancellationToken).ConfigureAwait(false) ?? sortCase;
                    continue;
                }
                return sortCase;
            }
            var reconciliation = PostalSortControl.RequireReconciliation(
                sortCase,
                $"postal-operation-{result.Status.ToString().ToLowerInvariant()}",
                _timeProvider.GetUtcNow());
            return await CommitAsync(sortCase, reconciliation, cancellationToken).ConfigureAwait(false) ?? sortCase;
        }
        return sortCase;
    }

    private async Task<ControllerOperationResult> DispatchControllerOperationAsync(
        PostalSortCase sortCase,
        PostalOperationKind kind,
        CancellationToken cancellationToken)
    {
        var operationId = new PostalOperationId(
            $"{kind.ToString().ToLowerInvariant()}-{sortCase.Id.Value:N}-{sortCase.AggregateRevision}");
        var body = JsonSerializer.SerializeToElement(new
        {
            postalSortCaseId = sortCase.Id.Value,
            routeIntentId = sortCase.RouteIntentId.Value,
            caseRevision = sortCase.AggregateRevision,
            physicalPort = sortCase.ExpectedPort!.Value.Value,
            exceptionRoute = sortCase.IsExceptionRoute,
        });
        var payloadHash = PostalTcpWire.HashBody(body);
        var recorded = await _operations.RecordRequestAsync(
            operationId,
            sortCase.Id,
            sortCase.RouteIntentId,
            kind,
            payloadHash,
            _lineWorker.OwnerEpoch,
            sortCase.PostalDeviceEpoch,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        if (recorded.Disposition is PostalOperationDisposition.Conflict or PostalOperationDisposition.DeviceEpochChanged)
        {
            return new ControllerOperationResult(recorded.Status, recorded.Detail, recorded.PostalDeviceEpoch, 0);
        }
        var requestId = $"request-{operationId.Value}";
        var request = Envelope(
            kind == PostalOperationKind.PreparePostalRoute
                ? PostalMessageKind.PreparePostalRoute
                : PostalMessageKind.ClearPostalRoute,
            requestId,
            operationId,
            _lineWorker.OwnerEpoch,
            sortCase.PostalDeviceEpoch,
            sortCase.LastPostalSourceSequence,
            body);
        PostalTcpEnvelope statusEnvelope;
        try
        {
            statusEnvelope = await ExchangeControllerOperationAsync(request, operationId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or TimeoutException or PostalProtocolException ||
            error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _connectionReady = false;
            var queryBody = JsonSerializer.SerializeToElement(new { });
            var query = Envelope(
                PostalMessageKind.GetPostalOperationStatus,
                $"query-{operationId.Value}",
                operationId,
                _lineWorker.OwnerEpoch,
                sortCase.PostalDeviceEpoch,
                sortCase.LastPostalSourceSequence,
                queryBody);
            statusEnvelope = await _postal.ExchangeAsync(query, cancellationToken).ConfigureAwait(false);
            var queriedStatus = PostalTcpMapper.ToStatus(statusEnvelope);
            await RecordControllerObservationAsync(operationId, queriedStatus, cancellationToken)
                .ConfigureAwait(false);
            if (queriedStatus.Status != PostalOperationStatus.NotSeen ||
                queriedStatus.AppliedDeviceEpoch != sortCase.PostalDeviceEpoch ||
                request.OwnerEpoch != _lineWorker.OwnerEpoch)
            {
                _connectionReady = true;
                return new ControllerOperationResult(
                    queriedStatus.Status,
                    queriedStatus.Detail,
                    queriedStatus.AppliedDeviceEpoch,
                    queriedStatus.AppliedSourceSequence);
            }
            statusEnvelope = await ExchangeControllerOperationAsync(request, operationId, cancellationToken)
                .ConfigureAwait(false);
        }
        var status = PostalTcpMapper.ToStatus(statusEnvelope);
        _connectionReady = true;
        await RecordControllerObservationAsync(operationId, status, cancellationToken).ConfigureAwait(false);
        return new ControllerOperationResult(
            status.Status,
            status.Detail,
            status.AppliedDeviceEpoch,
            status.AppliedSourceSequence);
    }

    private async Task<PostalTcpEnvelope> ExchangeControllerOperationAsync(
        PostalTcpEnvelope request,
        PostalOperationId operationId,
        CancellationToken cancellationToken)
    {
        var responses = await _postal.ExchangeManyAsync(request, 2, cancellationToken).ConfigureAwait(false);
        var observation = PostalTcpMapper.ToObservation(responses[1]);
        if (observation.OperationId != operationId || responses[1].TargetOperationId != operationId ||
            observation.OperationStatus is null)
        {
            throw new PostalProtocolException("operation-observation-correlation-mismatch");
        }
        return responses[0];
    }

    private Task<PostalOperationLedgerResult> RecordControllerObservationAsync(
        PostalOperationId operationId,
        PostalStatusBody status,
        CancellationToken cancellationToken) =>
        _operations.RecordObservationAsync(
            operationId,
            status.Status,
            status.Detail,
            status.AppliedDeviceEpoch,
            status.AppliedSourceSequence,
            _timeProvider.GetUtcNow(),
            cancellationToken);

    private async Task<PostalAuthorizationResult> AuthorizeWithMailboxAsync(
        PostalSortCase sortCase,
        PostalPhysicalEffect effect,
        CancellationToken cancellationToken)
    {
        var expectedLineRevision = _lineWorker.CurrentSnapshot?.AggregateRevision
            ?? throw new InvalidOperationException("Line snapshot unavailable for authorization.");
        PostalAuthorizationResult result = new(
            PostalAuthorizationDisposition.RevisionConflict,
            expectedLineRevision,
            sortCase.AggregateRevision,
            null);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            result = await _lineWorker.AuthorizePostalEffectAsync(
                new PostalAuthorizationRequest(
                    _profile.LineId,
                    sortCase.Id,
                    sortCase.RouteIntentId,
                    effect.EffectId,
                    _lineWorker.OwnerEpoch,
                    expectedLineRevision,
                    sortCase.AggregateRevision,
                    _profile.PostalTopologyDigest,
                    _timeProvider.GetUtcNow()),
                cancellationToken).ConfigureAwait(false);
            if (result.Disposition != PostalAuthorizationDisposition.RevisionConflict)
            {
                return result;
            }
            if (result.CaseRevision != sortCase.AggregateRevision || result.LineRevision <= 0)
            {
                return result;
            }
            expectedLineRevision = result.LineRevision;
        }
        return result;
    }

    private async Task<PostalSortCase?> CommitAsync(
        PostalSortCase current,
        PostalTransition transition,
        CancellationToken cancellationToken)
    {
        var committed = await _cases.CommitAsync(
            current.AggregateRevision,
            transition,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        return committed.Disposition == PostalTransitionDisposition.Committed
            ? transition.Snapshot
            : null;
    }

    private async Task RecordCausalAsync(
        string kind,
        string messageId,
        PostalSortCase sortCase,
        long sourceRevision,
        CancellationToken cancellationToken)
    {
        var hash = Hash($"{messageId}:{kind}:{sourceRevision}:{sortCase.Id.Value:D}:{sortCase.RouteIntentId.Value:D}:{sortCase.AggregateRevision}");
        var result = await _causalMailbox.PutAsync(
            new PostalCausalMessage(
                messageId,
                hash,
                kind,
                sourceRevision,
                sortCase.Id,
                sortCase.RouteIntentId,
                sortCase.AggregateRevision,
                "{}"),
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        if (result.Disposition is not (PostalCausalInboxDisposition.Accepted or PostalCausalInboxDisposition.Replay))
        {
            throw new InvalidOperationException($"Causal mailbox rejected {kind}: {result.Disposition}.");
        }
    }

    private static bool TryInputs(
        PostalSortExecutionRequest request,
        out PostalInputs inputs,
        out string code)
    {
        try
        {
            if (request.PostalSortCaseId == Guid.Empty || request.RouteIntentId == Guid.Empty ||
                request.ReadObservationId == Guid.Empty || request.HandlingCaseId == Guid.Empty ||
                request.PostalDeviceEpoch == 0 || request.SourceSequence == 0 ||
                !Enum.TryParse<RecognitionOutcome>(request.RecognitionOutcome, out var recognition) ||
                !Enum.IsDefined(recognition) || recognition == RecognitionOutcome.Pending)
            {
                throw new ArgumentException("Postal execution identity or recognition input is invalid.");
            }
            var expected = new PostalItemIdentifier(request.PostalScheme, request.PostalValue);
            PostalItemIdentifier? observed = null;
            if (request.ObservedPostalScheme is not null && request.ObservedPostalValue is not null)
            {
                observed = new PostalItemIdentifier(request.ObservedPostalScheme, request.ObservedPostalValue);
            }
            else if (recognition == RecognitionOutcome.Recognized)
            {
                observed = expected;
            }
            inputs = new PostalInputs(
                new TransitId(request.TransitId),
                new HandlingCaseId(request.HandlingCaseId),
                expected,
                observed,
                recognition,
                string.IsNullOrWhiteSpace(request.RoutingCode)
                    ? null
                    : new PostalRoutingCode(request.RoutingCode));
            code = "valid";
            return true;
        }
        catch (ArgumentException)
        {
            inputs = null!;
            code = "invalid-postal-execution-input";
            return false;
        }
    }

    private static PostalTcpEnvelope Envelope(
        PostalMessageKind kind,
        string requestId,
        PostalOperationId operationId,
        long ownerEpoch,
        ulong deviceEpoch,
        ulong sourceSequence,
        JsonElement body) => new(
        "postal-tcp-v1",
        kind,
        requestId,
        null,
        operationId,
        ownerEpoch,
        deviceEpoch,
        sourceSequence,
        DateTimeOffset.UtcNow,
        PostalTcpWire.HashBody(body),
        body);

    private static bool AcknowledgementMatches(
        IntegratedPostalAcknowledgement acknowledgement,
        CustomsPostalLogistics.LineHandling.Contracts.LinePostalEffect effect) =>
        acknowledgement.CommandSeen &&
        acknowledgement.OwnerEpoch == effect.OwnerEpoch &&
        acknowledgement.CommandSequence == effect.CommandSequence &&
        acknowledgement.EffectHash == StableHash(effect.EffectId.ToString("D")) &&
        acknowledgement.PayloadHash == StableHash(effect.PayloadHash) &&
        acknowledgement.AcceptedDestination == effect.Destination &&
        acknowledgement.Status is IntegratedV3AcknowledgementStatus.Accepted or
            IntegratedV3AcknowledgementStatus.Completed;

    private static ulong StableHash(string value) =>
        BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static PostalSortExecutionResult Rejected(string code) => new(
        false, code, null, null, null, null, null, null, null, null, null, null, false, false);

    private PostalSortExecutionResult Project(PostalSortCase sortCase, string code) => new(
        (sortCase.PhysicalOutcome is PostalPhysicalOutcome.PlannedRouteConfirmed or
            PostalPhysicalOutcome.ExceptionRouteConfirmed) && sortCase.RouteProgress == RouteProgress.ControllerCleared,
        code,
        sortCase.Id.Value,
        sortCase.RecognitionOutcome.ToString(),
        sortCase.ExceptionReason.ToString(),
        sortCase.RouteProgress.ToString(),
        sortCase.PhysicalOutcome.ToString(),
        sortCase.PinnedPlan is null
            ? null
            : $"{sortCase.PinnedPlan.CenterProfileId}/{sortCase.PinnedPlan.PlanId.Value}/{sortCase.PinnedPlan.PlanVersion.Value}",
        sortCase.PinnedPlan?.Checksum,
        sortCase.LogicalDestination?.Value,
        sortCase.ExpectedPort?.Value,
        sortCase.ObservedPort?.Value,
        _controllerSlotReady,
        sortCase.ControlEpisodes.Any(episode => episode.RetrievalRequired));
}

internal sealed record PostalInputs(
    TransitId TransitId,
    HandlingCaseId HandlingCaseId,
    PostalItemIdentifier ExpectedIdentifier,
    PostalItemIdentifier? ObservedIdentifier,
    RecognitionOutcome Recognition,
    PostalRoutingCode? RoutingCode);

internal sealed record ControllerOperationResult(
    PostalOperationStatus Status,
    string Detail,
    ulong DeviceEpoch,
    ulong SourceSequence);

internal union PostalCoordinatorMessage(PostalSortRequested, PostalRestrictionRequested);

internal sealed record PostalSortRequested(
    PostalSortExecutionRequest Request,
    TaskCompletionSource<PostalSortExecutionResult> Completion);

internal sealed record PostalRestrictionRequested(
    PostalRestrictionRequest Request,
    TaskCompletionSource<PostalRestrictionCommitResult> Completion);
