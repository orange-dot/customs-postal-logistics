using System.Collections.Immutable;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using CenterRuntime.Postgres;
using CustomsPostalLogistics.LineHandling.Modbus;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;
using CustomsPostalLogistics.Shared.Contracts;
using CustomsPostalLogistics.Xray.Contracts;
using CustomsPostalLogistics.Xray.MatrixTcp;
using CustomsPostalLogistics.Xray.Runtime;
using CustomsPostalLogistics.Xray.Serial;
using Microsoft.EntityFrameworkCore;

namespace CenterRuntime.Host;

public sealed record IntegratedHealth(
    string Status,
    bool DatabaseReady,
    bool LeaseOwned,
    bool ModbusReady,
    bool XrayReady,
    bool MatrixReady,
    bool RegistrationReady,
    bool CustomsReady,
    bool BusinessReady,
    string LineMode,
    long OwnerEpoch);

public sealed class IntegratedCenterRuntimeWorker : BackgroundService
{
    private readonly IntegratedCenterProfile _profile;
    private readonly TimeProvider _timeProvider;
    private readonly IDbContextFactory<CenterRuntimeDbContext> _contextFactory;
    private readonly TransitionStore _transitionStore;
    private readonly ProcessHistoryStore _historyStore;
    private readonly InboxStore _inboxStore;
    private readonly PostalAuthorizationStore _postalAuthorizationStore;
    private readonly PostalSortCaseStore _postalSortCaseStore;
    private readonly IntegratedModbusClient _modbus;
    private readonly IntegratedModbusV3Client _modbusV3;
    private readonly RegistrationClient _registration;
    private readonly CustomsClient _customs;
    private readonly MatrixTcpClient _matrixDecisions;
    private readonly MatrixTcpClient _matrixEvidence;
    private readonly Channel<IntegratedMailboxMessage> _mailbox;
    private readonly Channel<RegistrationJob> _registrationJobs;
    private readonly Channel<RecoverableEffect> _modbusDispatch;
    private readonly Channel<RecoverableEffect> _serialDispatch;
    private readonly CancellationTokenSource _ownershipLifetime = new();
    private LineAggregate? _state;
    private LineLease? _lease;
    private long _lastRegistrationRevision;
    private long _customsCursor;
    private volatile bool _databaseReady;
    private volatile bool _leaseOwned;
    private volatile bool _modbusReady;
    private volatile bool _xrayReady;
    private volatile bool _matrixDecisionReady;
    private volatile bool _matrixEvidenceReady;
    private volatile bool _registrationReady;
    private volatile bool _customsReady;

    public IntegratedCenterRuntimeWorker(
        IntegratedCenterProfile profile,
        TimeProvider timeProvider,
        IDbContextFactory<CenterRuntimeDbContext> contextFactory,
        TransitionStore transitionStore,
        ProcessHistoryStore historyStore,
        InboxStore inboxStore,
        PostalAuthorizationStore postalAuthorizationStore,
        PostalSortCaseStore postalSortCaseStore,
        IntegratedModbusClient modbus,
        IntegratedModbusV3Client modbusV3,
        RegistrationClient registration,
        CustomsClient customs,
        MatrixTcpClient matrixDecisions,
        MatrixEvidenceReader matrixEvidence)
    {
        _profile = profile;
        _timeProvider = timeProvider;
        _contextFactory = contextFactory;
        _transitionStore = transitionStore;
        _historyStore = historyStore;
        _inboxStore = inboxStore;
        _postalAuthorizationStore = postalAuthorizationStore;
        _postalSortCaseStore = postalSortCaseStore;
        _modbus = modbus;
        _modbusV3 = modbusV3;
        _registration = registration;
        _customs = customs;
        _matrixDecisions = matrixDecisions;
        _matrixEvidence = matrixEvidence.Client;
        _mailbox = Bounded<IntegratedMailboxMessage>(64, singleReader: true);
        _registrationJobs = Bounded<RegistrationJob>(8, singleReader: true);
        _modbusDispatch = Bounded<RecoverableEffect>(16, singleReader: true);
        _serialDispatch = Bounded<RecoverableEffect>(16, singleReader: true);
    }

    public bool BusinessReady => _databaseReady && _leaseOwned && _modbusReady && _xrayReady &&
        _matrixDecisionReady && _matrixEvidenceReady && _registrationReady && _customsReady &&
        _state?.Mode == LineOperationalMode.Operational;

    public LineAggregate? CurrentSnapshot => _state;

    public string LineId => _profile.LineId;

    public long OwnerEpoch => _lease?.Epoch ?? 0;

    public CancellationToken LeaseLostToken => _lease?.LeaseLost ?? new CancellationToken(canceled: true);

    public IntegratedHealth Health => new(
        BusinessReady ? "ready" : "not-ready",
        _databaseReady,
        _leaseOwned,
        _modbusReady,
        _xrayReady,
        _matrixDecisionReady && _matrixEvidenceReady,
        _registrationReady,
        _customsReady,
        BusinessReady,
        _state?.Mode.ToString().ToLowerInvariant() ?? "starting",
        _lease?.Epoch ?? 0);

    public async Task<bool> TrackTransitAsync(
        IntegratedTransitRequest request,
        CancellationToken cancellationToken)
    {
        if (!_leaseOwned)
        {
            return false;
        }
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _mailbox.Writer.WriteAsync(new TrackTransitRequested(request, completion), cancellationToken)
            .ConfigureAwait(false);
        return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<PostalAuthorizationResult> AuthorizePostalEffectAsync(
        PostalAuthorizationRequest request,
        CancellationToken cancellationToken)
    {
        if (!_leaseOwned || request.ExpectedOwnerEpoch != OwnerEpoch)
        {
            return new PostalAuthorizationResult(
                PostalAuthorizationDisposition.OwnershipLost,
                CurrentSnapshot?.AggregateRevision ?? 0,
                request.ExpectedCaseRevision,
                null);
        }
        var completion = new TaskCompletionSource<PostalAuthorizationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _mailbox.Writer.WriteAsync(new PostalAuthorizationRequested(request, completion), cancellationToken)
            .ConfigureAwait(false);
        return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SeedReleasedHandoffAsync(
        ReleasedHandoffSeedRequest request,
        CancellationToken cancellationToken)
    {
        if (!_profile.PostalSortingEnabled || !_leaseOwned)
        {
            return false;
        }
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _mailbox.Writer.WriteAsync(new ReleasedHandoffSeedRequested(request, completion), cancellationToken)
            .ConfigureAwait(false);
        return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<PostalLineAdmissionResult> AdmitPostalCaseAsync(
        PostalLineAdmissionCommand request,
        CancellationToken cancellationToken)
    {
        if (!_profile.PostalSortingEnabled || !_leaseOwned)
        {
            return new PostalLineAdmissionResult(false, "line-owner-not-ready", null);
        }
        var completion = new TaskCompletionSource<PostalLineAdmissionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await _mailbox.Writer.WriteAsync(new PostalAdmissionRequested(request, completion), cancellationToken)
            .ConfigureAwait(false);
        return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await MigrationsReadyAsync(stoppingToken).ConfigureAwait(false))
        {
            return;
        }
        _databaseReady = true;
        var acquisition = await LineLease.AcquireAsync(
            _profile.PostgresConnectionString,
            _profile.LineId,
            _profile.OwnerInstanceId,
            _timeProvider,
            TimeSpan.FromSeconds(1),
            stoppingToken).ConfigureAwait(false);
        if (acquisition is not LineLeaseAcquired(var lease))
        {
            await WaitForStopAsync(stoppingToken).ConfigureAwait(false);
            return;
        }

        _lease = lease;
        _leaseOwned = true;
        _state = await _transitionStore.LoadAsync(_profile.LineId, stoppingToken).ConfigureAwait(false)
            ?? LineAggregate.Starting(_profile.LineId, lease.Epoch);
        if (_state.LineOwnerEpoch != lease.Epoch)
        {
            _state = _state with { LineOwnerEpoch = lease.Epoch, Mode = LineOperationalMode.Reconciling };
        }
        var recoverySet = await _transitionStore.LoadRecoverySetAsync(
            _profile.LineId, lease.Epoch, stoppingToken).ConfigureAwait(false);
        if (recoverySet.Any(effect => effect.RequiresReconciliation))
        {
            _mailbox.Writer.TryWrite(new ReconciliationRequested("owner-epoch-effect-recovery-required"));
        }
        foreach (var effect in recoverySet.Where(effect =>
                     !effect.RequiresReconciliation &&
                     effect.Status is PhysicalEffectStatus.Written or PhysicalEffectStatus.DispatchUncertain))
        {
            var target = effect.CommandKind.StartsWith("Xray", StringComparison.Ordinal)
                ? _serialDispatch
                : _modbusDispatch;
            target.Writer.TryWrite(effect);
        }

        using var dispatchCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            stoppingToken,
            lease.LeaseLost,
            _ownershipLifetime.Token);
        var token = dispatchCancellation.Token;
        try
        {
            var loops = new[]
            {
                RunMailboxAsync(token),
                RunModbusObservationAsync(token),
                RunRegistrationAsync(token),
                RunCustomsPollingAsync(token),
                RunMatrixReaderAsync(_matrixDecisions, "decisions", token),
                RunMatrixReaderAsync(_matrixEvidence, "evidence", token),
                RunOutboxRecoveryAsync(token),
                RunModbusDispatchAsync(token),
                RunSerialDispatchAsync(token),
            };
            await Task.WhenAll(loops).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            _leaseOwned = false;
            _modbusReady = false;
            _xrayReady = false;
            await lease.DisposeAsync().ConfigureAwait(false);
        }
    }

    public override void Dispose()
    {
        _ownershipLifetime.Dispose();
        base.Dispose();
    }

    private async Task RunMailboxAsync(CancellationToken cancellationToken)
    {
        await foreach (var message in _mailbox.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            switch (message)
            {
                case TrackTransitRequested(var request, var completion):
                    completion.TrySetResult(await ApplyTrackTransitAsync(request, cancellationToken).ConfigureAwait(false));
                    break;
                case LineSnapshotReceived(var outcome):
                    await ApplySnapshotAsync(outcome, cancellationToken).ConfigureAwait(false);
                    break;
                case RegistrationLookupReceived(var job, var outcome):
                    await ApplyRegistrationAsync(job, outcome, cancellationToken).ConfigureAwait(false);
                    break;
                case CustomsPollReceived(var outcome):
                    await ApplyCustomsAsync(outcome, cancellationToken).ConfigureAwait(false);
                    break;
                case MatrixInputReceived(var role, var outcome):
                    await ApplyMatrixAsync(role, outcome, cancellationToken).ConfigureAwait(false);
                    break;
                case SerialOperationReceived(var effect, var result):
                    await ApplySerialOperationAsync(effect, result, cancellationToken).ConfigureAwait(false);
                    break;
                case EffectLifecycleReceived(var effectId, var status):
                    await ApplyTransitionAsync(
                        IntegratedLineControl.RecordEffectStatus(State, effectId, status, _timeProvider.GetUtcNow()),
                        cancellationToken).ConfigureAwait(false);
                    break;
                case ReconciliationRequested(var reason):
                    await ApplyTransitionAsync(
                        IntegratedLineControl.RequireReconciliation(State, reason, _timeProvider.GetUtcNow()),
                        cancellationToken).ConfigureAwait(false);
                    break;
                case PostalAuthorizationRequested(var request, var completion):
                    var authorization = await _postalAuthorizationStore.AuthorizeAndClaimAsync(request, cancellationToken)
                        .ConfigureAwait(false);
                    if (authorization.Disposition == PostalAuthorizationDisposition.AuthorizedAndClaimed)
                    {
                        _state = await _transitionStore.LoadAsync(_profile.LineId, cancellationToken).ConfigureAwait(false)
                            ?? State with { Mode = LineOperationalMode.Reconciling };
                    }
                    completion.TrySetResult(authorization);
                    break;
                case ReleasedHandoffSeedRequested(var request, var completion):
                    completion.TrySetResult(await ApplyReleasedHandoffSeedAsync(request, cancellationToken)
                        .ConfigureAwait(false));
                    break;
                case PostalAdmissionRequested(var request, var completion):
                    completion.TrySetResult(await ApplyPostalAdmissionAsync(request, cancellationToken)
                        .ConfigureAwait(false));
                    break;
                case null:
                    throw new InvalidOperationException("Line mailbox received an invalid message.");
            }
        }
    }

    private async Task RunModbusObservationAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var outcome = await ReadLineSnapshotAsync(cancellationToken).ConfigureAwait(false);
            _modbusReady = outcome is IntegratedSnapshotRead;
            await _mailbox.Writer.WriteAsync(new LineSnapshotReceived(outcome), cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(100), _timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RunRegistrationAsync(CancellationToken cancellationToken)
    {
        await foreach (var job in _registrationJobs.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            var outcome = await _registration.LookupAsync(
                job.RequestId,
                job.SourceRevision,
                job.SnapshotAt,
                job.Candidates,
                cancellationToken).ConfigureAwait(false);
            _registrationReady = outcome is RegistrationLookupCompleted;
            await _mailbox.Writer.WriteAsync(new RegistrationLookupReceived(job, outcome), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task RunCustomsPollingAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var outcome = await _customs.PollAsync(_customsCursor, cancellationToken).ConfigureAwait(false);
            if (outcome is CustomsPollCompleted(var cursor, var statements, _))
            {
                foreach (var statement in statements)
                {
                    await _historyStore.AppendCustomsStatementAsync(statement, cancellationToken).ConfigureAwait(false);
                }
                _customsCursor = cursor;
                _customsReady = true;
            }
            else if (outcome is CustomsPollGap(_, _, _, var prefix))
            {
                foreach (var statement in prefix)
                {
                    await _historyStore.AppendCustomsStatementAsync(statement, cancellationToken).ConfigureAwait(false);
                }
                _customsReady = false;
            }
            else
            {
                _customsReady = false;
            }
            await _mailbox.Writer.WriteAsync(new CustomsPollReceived(outcome), cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(200), _timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RunMatrixReaderAsync(
        MatrixTcpClient client,
        string role,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await client.ConnectAndSubscribeAsync(
                    new MatrixMessageId($"{_profile.OwnerInstanceId}-{role}"),
                    _timeProvider.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
                SetMatrixReady(role, true);
                while (!cancellationToken.IsCancellationRequested)
                {
                    var outcome = await client.ReadAsync(cancellationToken).ConfigureAwait(false);
                    if (outcome is MatrixMessageDisconnected or MatrixMessageInvalidFrame)
                    {
                        SetMatrixReady(role, false);
                        break;
                    }
                    await _mailbox.Writer.WriteAsync(new MatrixInputReceived(role, outcome), cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is IOException or SocketException or InvalidOperationException)
            {
                SetMatrixReady(role, false);
            }
            await Task.Delay(TimeSpan.FromMilliseconds(200), _timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RunOutboxRecoveryAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var lease = _lease;
            if (lease is null || !lease.IsHeld)
            {
                await _ownershipLifetime.CancelAsync().ConfigureAwait(false);
                return;
            }
            var effect = await _transitionStore.ClaimNextAsync(
                _profile.LineId,
                lease.Epoch,
                _timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);
            if (effect is null)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), _timeProvider, cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (effect.RequiresReconciliation)
            {
                await _mailbox.Writer.WriteAsync(
                    new ReconciliationRequested("claimed-effect-requires-reconciliation"),
                    cancellationToken).ConfigureAwait(false);
                continue;
            }
            var target = effect.CommandKind.StartsWith("Xray", StringComparison.Ordinal)
                ? _serialDispatch
                : _modbusDispatch;
            await target.Writer.WriteAsync(effect, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RunModbusDispatchAsync(CancellationToken cancellationToken)
    {
        await foreach (var recoverable in _modbusDispatch.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            var effect = ToPhysicalEffect(recoverable);
            if (recoverable.Status is PhysicalEffectStatus.Written or PhysicalEffectStatus.DispatchUncertain)
            {
                await ReconcileUncertainModbusAsync(effect with { Status = recoverable.Status }, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }
            var kind = recoverable.CommandKind switch
            {
                "HandoffToXray" => IntegratedCommandKind.HandoffToXray,
                "Dp2Release" => IntegratedCommandKind.Dp2Release,
                "Dp2Inspection" => IntegratedCommandKind.Dp2Inspection,
                "Dp2Hold" => IntegratedCommandKind.Dp2Hold,
                _ => throw new InvalidOperationException($"Unsupported Modbus effect {recoverable.CommandKind}."),
            };
            var write = await WriteLineCommandAsync(effect, kind, cancellationToken).ConfigureAwait(false);
            switch (write)
            {
                case IntegratedCommandWritten:
                    await _transitionStore.AdvanceEffectAsync(
                        effect.EffectId, effect.OwnerEpoch, PhysicalEffectStatus.Claimed,
                        PhysicalEffectStatus.Written, _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                    var acknowledgement = await ReadLineAcknowledgementAsync(cancellationToken).ConfigureAwait(false);
                    if (acknowledgement.OwnerEpoch == effect.OwnerEpoch &&
                        acknowledgement.CommandSequence == effect.CommandSequence &&
                        acknowledgement.CommandSeen &&
                        acknowledgement.Status is IntegratedAcknowledgementStatus.Accepted or IntegratedAcknowledgementStatus.Completed)
                    {
                        await _transitionStore.AdvanceEffectAsync(
                            effect.EffectId, effect.OwnerEpoch, PhysicalEffectStatus.Written,
                            PhysicalEffectStatus.DeviceAcknowledged, _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                        await _mailbox.Writer.WriteAsync(
                            new EffectLifecycleReceived(effect.EffectId, PhysicalEffectStatus.DeviceAcknowledged),
                            cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await _mailbox.Writer.WriteAsync(new ReconciliationRequested("modbus-acknowledgement-mismatch"), cancellationToken)
                            .ConfigureAwait(false);
                    }
                    break;
                case IntegratedDispatchUncertain:
                    await _transitionStore.AdvanceEffectAsync(
                        effect.EffectId, effect.OwnerEpoch, PhysicalEffectStatus.Claimed,
                        PhysicalEffectStatus.DispatchUncertain, _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                    await ReconcileUncertainModbusAsync(
                        effect with { Status = PhysicalEffectStatus.DispatchUncertain },
                        cancellationToken).ConfigureAwait(false);
                    break;
                case IntegratedCommandRejected(var code):
                    await _mailbox.Writer.WriteAsync(new ReconciliationRequested($"modbus-command-rejected:{code}"), cancellationToken)
                        .ConfigureAwait(false);
                    break;
                case null:
                    throw new InvalidOperationException("Invalid Modbus dispatch outcome.");
            }
        }
    }

    private async Task RunSerialDispatchAsync(CancellationToken cancellationToken)
    {
        TcpClient? transport = null;
        XrayV2SerialAdapter? adapter = null;
        long deviceEpoch = await _historyStore.LoadLastXrayDeviceEpochAsync(_profile.LineId, cancellationToken)
            .ConfigureAwait(false) ?? 0;
        try
        {
            await foreach (var recoverable in _serialDispatch.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (transport is null || !transport.Connected || adapter is null)
                {
                    if (adapter is not null)
                    {
                        await adapter.DisposeAsync().ConfigureAwait(false);
                    }
                    transport?.Dispose();
                    transport = new TcpClient();
                    await transport.ConnectAsync(_profile.XrayHost, _profile.XrayPort, cancellationToken).ConfigureAwait(false);
                    adapter = new XrayV2SerialAdapter(
                        transport.GetStream(),
                        new XrayV2SerialOptions(2048, _profile.OperationTimeout),
                        _timeProvider,
                        leaveOpen: true);
                    _xrayReady = true;
                }

                var operationKind = ParseXrayOperationKind(recoverable.CommandKind);
                var command = new XrayV2OperationCommand(
                    new XrayOperationId(recoverable.EffectId.ToString("D")),
                    recoverable.PayloadHash,
                    recoverable.OwnerEpoch,
                    operationKind);
                var recoveredFromUncertainDispatch = recoverable.Status is
                    PhysicalEffectStatus.Written or PhysicalEffectStatus.DispatchUncertain;
                XrayV2ExchangeOutcome outcome;
                if (recoveredFromUncertainDispatch)
                {
                    if (deviceEpoch <= 0)
                    {
                        await _mailbox.Writer.WriteAsync(
                            new ReconciliationRequested("xray-recovery-device-epoch-unknown"),
                            cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    outcome = await adapter.GetStatusAsync(command.OperationId, deviceEpoch, cancellationToken).ConfigureAwait(false);
                    if (outcome is XrayV2ResultReceived({ Status: XrayOperationStatus.NotSeen }))
                    {
                        outcome = await adapter.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    outcome = await adapter.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
                }
                if (outcome is XrayV2DispatchUncertain && deviceEpoch > 0)
                {
                    await _transitionStore.AdvanceEffectAsync(
                        recoverable.EffectId, recoverable.OwnerEpoch, PhysicalEffectStatus.Claimed,
                        PhysicalEffectStatus.DispatchUncertain, _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                    recoveredFromUncertainDispatch = true;
                    await adapter.DisposeAsync().ConfigureAwait(false);
                    transport.Dispose();
                    transport = new TcpClient();
                    await transport.ConnectAsync(_profile.XrayHost, _profile.XrayPort, cancellationToken).ConfigureAwait(false);
                    adapter = new XrayV2SerialAdapter(
                        transport.GetStream(),
                        new XrayV2SerialOptions(2048, _profile.OperationTimeout),
                        _timeProvider,
                        leaveOpen: true);
                    outcome = await adapter.GetStatusAsync(command.OperationId, deviceEpoch, cancellationToken).ConfigureAwait(false);
                    if (outcome is XrayV2ResultReceived({ Status: XrayOperationStatus.NotSeen }))
                    {
                        outcome = await adapter.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
                    }
                }
                switch (outcome)
                {
                    case XrayV2ResultReceived(var result):
                        deviceEpoch = result.DeviceEpoch;
                        var expectedStatus = recoveredFromUncertainDispatch
                            ? PhysicalEffectStatus.DispatchUncertain
                            : PhysicalEffectStatus.Claimed;
                        if (expectedStatus == PhysicalEffectStatus.Claimed)
                        {
                            await _transitionStore.AdvanceEffectAsync(
                                recoverable.EffectId, recoverable.OwnerEpoch, expectedStatus,
                                PhysicalEffectStatus.Written, _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                            expectedStatus = PhysicalEffectStatus.Written;
                        }
                        if (result.Status is XrayOperationStatus.Accepted or XrayOperationStatus.Completed or XrayOperationStatus.ReturnReady)
                        {
                            await _transitionStore.AdvanceEffectAsync(
                                recoverable.EffectId, recoverable.OwnerEpoch, expectedStatus,
                                PhysicalEffectStatus.DeviceAcknowledged, _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                        }
                        await _mailbox.Writer.WriteAsync(new SerialOperationReceived(recoverable, result), cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    case XrayV2DispatchUncertain:
                        await _transitionStore.AdvanceEffectAsync(
                            recoverable.EffectId, recoverable.OwnerEpoch, PhysicalEffectStatus.Claimed,
                            PhysicalEffectStatus.DispatchUncertain, _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                        await _mailbox.Writer.WriteAsync(new ReconciliationRequested("xray-dispatch-uncertain-without-epoch"), cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    case XrayV2Disconnected:
                        _xrayReady = false;
                        await _mailbox.Writer.WriteAsync(new ReconciliationRequested("xray-disconnected"), cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    case XrayV2InvalidResponse(var code):
                        await _mailbox.Writer.WriteAsync(new ReconciliationRequested($"xray-invalid:{code}"), cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    case null:
                        throw new InvalidOperationException("Invalid X-ray dispatch outcome.");
                }
            }
        }
        finally
        {
            _xrayReady = false;
            if (adapter is not null)
            {
                await adapter.DisposeAsync().ConfigureAwait(false);
            }
            transport?.Dispose();
        }
    }

    private async Task ApplySnapshotAsync(
        ReadIntegratedSnapshotOutcome outcome,
        CancellationToken cancellationToken)
    {
        switch (outcome)
        {
            case IntegratedSnapshotRead(var snapshot):
                await ApplyTransitionAsync(
                    IntegratedLineControl.ObserveCoherentSnapshot(State, snapshot),
                    cancellationToken).ConfigureAwait(false);
                if (snapshot.SourceRevision > _lastRegistrationRevision && snapshot.Dp1CandidateHashes.Length > 0)
                {
                    _lastRegistrationRevision = snapshot.SourceRevision;
                    var candidates = snapshot.Dp1CandidateHashes
                        .Select(hash => new PostalItemIdentifier("synthetic-hash64", hash.ToString("x16")))
                        .ToImmutableArray();
                    var transitIds = candidates.Select((_, index) => new TransitId($"dp1-{snapshot.SourceRevision}-{index}"))
                        .ToImmutableArray();
                    await _registrationJobs.Writer.WriteAsync(new RegistrationJob(
                        $"registration-{_profile.LineId}-{snapshot.SourceRevision}",
                        snapshot.SourceRevision,
                        snapshot.ObservedAt,
                        transitIds,
                        candidates), cancellationToken).ConfigureAwait(false);
                }
                await ApplyPhysicalObservationsAsync(snapshot, cancellationToken).ConfigureAwait(false);
                break;
            case IntegratedSnapshotTorn:
                await ApplyTransitionAsync(
                    IntegratedLineControl.RequireReconciliation(State, "torn-snapshot", _timeProvider.GetUtcNow()),
                    cancellationToken).ConfigureAwait(false);
                break;
            case IntegratedCandidateOverflow(var count):
                await ApplyTransitionAsync(
                    IntegratedLineControl.RequireReconciliation(State, $"candidate-overflow:{count}", _timeProvider.GetUtcNow()),
                    cancellationToken).ConfigureAwait(false);
                break;
            case IntegratedSnapshotTimedOut:
                await ApplyTransitionAsync(
                    IntegratedLineControl.RequireReconciliation(State, "modbus-timeout", _timeProvider.GetUtcNow()),
                    cancellationToken).ConfigureAwait(false);
                break;
            case IntegratedSnapshotDisconnected:
                await ApplyTransitionAsync(
                    IntegratedLineControl.RequireReconciliation(State, "modbus-disconnected", _timeProvider.GetUtcNow()),
                    cancellationToken).ConfigureAwait(false);
                break;
            case IntegratedSnapshotInvalid(var code):
                await ApplyTransitionAsync(
                    IntegratedLineControl.RequireReconciliation(State, $"modbus-invalid:{code}", _timeProvider.GetUtcNow()),
                    cancellationToken).ConfigureAwait(false);
                break;
            case null:
                throw new InvalidOperationException("Invalid integrated snapshot outcome.");
        }
    }

    private async Task<bool> ApplyTrackTransitAsync(
        IntegratedTransitRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var route = request.Route switch
            {
                "import" => TransitRoute.ImportContinuation,
                "outward" => TransitRoute.Outward,
                "rework" => TransitRoute.Rework,
                "manual" => TransitRoute.ManualHandling,
                _ => throw new ArgumentException("Unknown transit route."),
            };
            var transit = new TransitState(
                new TransitId(request.TransitId),
                request.HandlingCaseId is { } handlingCase ? new HandlingCaseId(handlingCase) : null,
                request.PostalScheme is not null && request.PostalValue is not null
                    ? new PostalItemIdentifier(request.PostalScheme, request.PostalValue)
                    : null,
                route,
                request.Location,
                XrayOwnershipPhase.MainLineOwned,
                false,
                false,
                false,
                CustomsDisposition.Unknown,
                0,
                PhysicalOutcome.None);
            return await ApplyTransitionAsync(
                IntegratedLineControl.TrackTransit(State, transit, _timeProvider.GetUtcNow()),
                cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private async Task<bool> ApplyReleasedHandoffSeedAsync(
        ReleasedHandoffSeedRequest request,
        CancellationToken cancellationToken)
    {
        if (State.Mode != LineOperationalMode.Operational ||
            State.Transits.ContainsKey(new TransitId(request.TransitId)))
        {
            return false;
        }
        TransitState transit;
        try
        {
            transit = new TransitState(
                new TransitId(request.TransitId),
                new HandlingCaseId(request.HandlingCaseId),
                new PostalItemIdentifier(request.PostalScheme, request.PostalValue),
                TransitRoute.ImportContinuation,
                "dp2",
                XrayOwnershipPhase.MainLineReturned,
                UpstreamDepartureConfirmed: true,
                XrayHandoffRecorded: true,
                XrayReturnReady: true,
                CustomsDisposition.ReleaseReady,
                CustomsEpisode: 1,
                PhysicalOutcome.None);
        }
        catch (ArgumentException)
        {
            return false;
        }

        var at = _timeProvider.GetUtcNow();
        if (!await ApplyTransitionAsync(IntegratedLineControl.TrackTransit(State, transit, at), cancellationToken)
                .ConfigureAwait(false))
        {
            return false;
        }
        if (!await ApplyTransitionAsync(
                IntegratedLineControl.SetDp2Occupancy(State, [transit.TransitId], 1, true, at),
                cancellationToken).ConfigureAwait(false))
        {
            return false;
        }
        return await ApplyTransitionAsync(
            IntegratedLineControl.ConfirmDp2PhysicalOutcome(State, Dp2SurfaceDecision.Release, at),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<PostalLineAdmissionResult> ApplyPostalAdmissionAsync(
        PostalLineAdmissionCommand request,
        CancellationToken cancellationToken)
    {
        State.Transits.TryGetValue(request.TransitId, out var transit);
        var occupants = State.SurfaceOccupancy.TryGetValue("dp2", out var currentOccupants)
            ? currentOccupants
            : [];
        var decision = PostalSortControl.Admit(
            new PostalAdmissionFacts(
                request.HandlingCaseId,
                request.TransitId,
                request.PostalIdentifier,
                HandlingCaseExists: transit?.HandlingCaseId == request.HandlingCaseId &&
                    transit.PostalItemIdentifier == request.PostalIdentifier,
                ReleasedHandoffConfirmed: transit?.PhysicalOutcome == PhysicalOutcome.ReleasedHandoffConfirmed,
                PostalSurfaceOccupancyCoherent: occupants.Count == 1 && occupants.Contains(request.TransitId),
                PostalSurfaceOccupantCount: occupants.Count,
                PostalSurfaceOccupant: occupants.Count == 1 ? occupants.Single() : null,
                ActiveRestriction: false,
                ControllerSlotReady: request.ControllerSlotReady,
                SourceAggregateRevision: State.AggregateRevision),
            request.PostalSortCaseId,
            request.RouteIntentId,
            _timeProvider.GetUtcNow());
        if (!decision.Accepted || decision.Case is not { } sortCase)
        {
            return new PostalLineAdmissionResult(false, decision.Code, decision.Case);
        }
        var persisted = await _postalSortCaseStore.AdmitAsync(
            _profile.LineId,
            sortCase,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        if (persisted.Disposition is PostalAdmissionDisposition.Admitted or PostalAdmissionDisposition.Idempotent)
        {
            var current = persisted.Disposition == PostalAdmissionDisposition.Idempotent
                ? await _postalSortCaseStore.LoadAsync(sortCase.Id, cancellationToken).ConfigureAwait(false)
                : sortCase;
            return new PostalLineAdmissionResult(true, persisted.Disposition.ToString(), current);
        }
        return new PostalLineAdmissionResult(
            false,
            $"admission-{persisted.Disposition.ToString().ToLowerInvariant()}",
            null);
    }

    private async Task ApplyRegistrationAsync(
        RegistrationJob job,
        RegistrationLookupOutcome outcome,
        CancellationToken cancellationToken)
    {
        if (outcome is not RegistrationLookupCompleted(var result, _, _))
        {
            await ApplyTransitionAsync(
                IntegratedLineControl.RequireReconciliation(State, "registration-unavailable-or-conflict", _timeProvider.GetUtcNow()),
                cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!result.IsCoherentFor(job.SourceRevision, job.SnapshotAt))
        {
            await ApplyTransitionAsync(
                IntegratedLineControl.RequireReconciliation(State, "registration-incoherent", _timeProvider.GetUtcNow()),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        await _historyStore.RecordRegistrationSnapshotAsync(
            _profile.LineId,
            result.SourceRevision,
            result.SnapshotTime,
            JsonSerializer.Serialize(new
            {
                sourceRevision = result.SourceRevision,
                candidates = result.Candidates.Select(candidate => new
                {
                    transitId = candidate.TransitId.Value,
                    route = candidate.Decision.ToString(),
                }),
            }),
            cancellationToken).ConfigureAwait(false);
        var transits = State.Transits;
        for (var index = 0; index < result.Candidates.Length && index < job.TransitIds.Length; index++)
        {
            var candidate = result.Candidates[index];
            var matched = transits.Values.SingleOrDefault(existing =>
                existing.PostalItemIdentifier is { } postalIdentifier &&
                candidate.Aliases.Contains(postalIdentifier));
            var transitId = matched?.TransitId ?? job.TransitIds[index];
            var transit = matched is null
                ? new TransitState(
                    transitId,
                    candidate.HandlingCaseId,
                    candidate.Aliases.FirstOrDefault(),
                    candidate.Decision,
                    "dp1",
                    XrayOwnershipPhase.MainLineOwned,
                    false,
                    false,
                    false,
                    CustomsDisposition.Unknown,
                    0,
                    PhysicalOutcome.None)
                : matched with
                {
                    HandlingCaseId = candidate.HandlingCaseId,
                    PostalItemIdentifier = candidate.Aliases.FirstOrDefault(),
                    Route = candidate.Decision,
                    Location = "dp1",
                };
            transits = transits.SetItem(transitId, transit);
        }
        var transition = new IntegratedLineTransition(
            State with { Transits = transits },
            [new DomainEvent("RegistrationBatchApplied", job.SourceRevision.ToString(), _timeProvider.GetUtcNow())],
            []);
        await ApplyTransitionAsync(transition, cancellationToken).ConfigureAwait(false);
        foreach (var transit in State.Transits.Values.Where(transit => transit.Route == TransitRoute.ImportContinuation))
        {
            await EnqueueEffectIfMissingAsync(transit, "HandoffToXray", cancellationToken).ConfigureAwait(false);
            await EnqueueEffectIfMissingAsync(transit, "XrayHandoff", cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ApplyCustomsAsync(CustomsPollOutcome outcome, CancellationToken cancellationToken)
    {
        if (outcome is CustomsPollGap(_, var expected, var observed, _))
        {
            await ApplyTransitionAsync(
                IntegratedLineControl.RequireReconciliation(State, $"customs-gap:{expected}:{observed}", _timeProvider.GetUtcNow()),
                cancellationToken).ConfigureAwait(false);
            return;
        }
        if (outcome is not CustomsPollCompleted)
        {
            return;
        }

        var history = await _historyStore.LoadCustomsHistoryAsync(cancellationToken).ConfigureAwait(false);
        var transits = State.Transits;
        foreach (var pair in transits)
        {
            if (pair.Value.HandlingCaseId is not { } handlingCaseId)
            {
                continue;
            }
            var disposition = CustomsControl.Evaluate(history, handlingCaseId);
            transits = transits.SetItem(pair.Key, pair.Value with { CustomsDisposition = disposition });
        }
        await ApplyTransitionAsync(new IntegratedLineTransition(
            State with { Transits = transits },
            [new DomainEvent("CustomsHistoryApplied", _customsCursor.ToString(), _timeProvider.GetUtcNow())],
            []), cancellationToken).ConfigureAwait(false);
        await EnsureDp2CommandAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyMatrixAsync(
        string role,
        ReadMatrixMessageOutcome outcome,
        CancellationToken cancellationToken)
    {
        if (outcome is not MatrixMessageRead(var message))
        {
            return;
        }
        var (messageId, payload) = message switch
        {
            MatrixDecisionReceived decision => (decision.MessageId.Value, JsonSerializer.Serialize(new { kind = "decision" })),
            MatrixEvidenceReceived evidence => (evidence.MessageId.Value, JsonSerializer.Serialize(new { kind = "evidence" })),
            null => throw new InvalidOperationException("Invalid Matrix message."),
        };
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        await _inboxStore.PutAsync($"matrix-{role}", "matrix-synthetic-v1", messageId, hash, payload,
            _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplySerialOperationAsync(
        RecoverableEffect effect,
        XrayOperationResult result,
        CancellationToken cancellationToken)
    {
        if (effect.TransitId is not { } transitId)
        {
            await ApplyTransitionAsync(
                IntegratedLineControl.RequireReconciliation(State, "xray-operation-without-transit", _timeProvider.GetUtcNow()),
                cancellationToken).ConfigureAwait(false);
            return;
        }
        var expected = new XrayOperationRecord(
            new XrayOperationId(effect.EffectId.ToString("D")),
            transitId,
            effect.PayloadHash,
            ParseXrayOperationKind(effect.CommandKind),
            result.DeviceEpoch,
            effect.OwnerEpoch,
            result.Status);
        if (result.Status is XrayOperationStatus.Accepted or XrayOperationStatus.Completed or XrayOperationStatus.ReturnReady)
        {
            await ApplyTransitionAsync(
                IntegratedLineControl.RecordEffectStatus(
                    State, effect.EffectId, PhysicalEffectStatus.DeviceAcknowledged, _timeProvider.GetUtcNow()),
                cancellationToken).ConfigureAwait(false);
        }
        var durable = await _historyStore.RecordXrayOperationAsync(
            _profile.LineId, expected, _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        if (durable is DurableWriteConflict || result.Status is
            XrayOperationStatus.OperationConflict or
            XrayOperationStatus.OperationUnknownAfterRestart or
            XrayOperationStatus.StaleOwnerEpoch)
        {
            await ApplyTransitionAsync(
                IntegratedLineControl.RequireReconciliation(State, $"xray-status:{result.Status}", _timeProvider.GetUtcNow()),
                cancellationToken).ConfigureAwait(false);
            return;
        }
        var transition = expected.OperationKind switch
        {
            XrayOperationKind.Handoff when result.Status == XrayOperationStatus.Accepted =>
                IntegratedLineControl.RecordXrayHandoff(State, transitId, _timeProvider.GetUtcNow()),
            XrayOperationKind.Return when result.Status == XrayOperationStatus.ReturnReady =>
                IntegratedLineControl.RecordXrayReturnReady(State, transitId, _timeProvider.GetUtcNow()),
            XrayOperationKind.Acquisition or XrayOperationKind.Clear => new IntegratedLineTransition(
                State,
                [new DomainEvent($"Xray{expected.OperationKind}Recorded", transitId.Value, _timeProvider.GetUtcNow())],
                []),
            _ => IntegratedLineControl.RequireReconciliation(State, "xray-status-incompatible", _timeProvider.GetUtcNow()),
        };
        await ApplyTransitionAsync(transition, cancellationToken).ConfigureAwait(false);
        await EnsureXrayProgressAsync(transitId, cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyPhysicalObservationsAsync(
        CoherentLineSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var state = State;
        var xrayTransit = state.Transits.Values.FirstOrDefault(transit =>
            transit.Route == TransitRoute.ImportContinuation &&
            transit.XrayOwnership is not XrayOwnershipPhase.MainLineReturned);
        if (snapshot.XrayUpstreamBoundary && xrayTransit is not null)
        {
            await ApplyTransitionAsync(
                IntegratedLineControl.ConfirmUpstreamDeparture(State, xrayTransit.TransitId, snapshot.ObservedAt),
                cancellationToken).ConfigureAwait(false);
        }
        if (snapshot.XrayDownstreamBoundary && xrayTransit is not null)
        {
            await ApplyTransitionAsync(
                IntegratedLineControl.ConfirmDownstreamReturn(State, xrayTransit.TransitId, snapshot.ObservedAt),
                cancellationToken).ConfigureAwait(false);
        }

        if (xrayTransit is not null)
        {
            await EnsureXrayProgressAsync(xrayTransit.TransitId, cancellationToken).ConfigureAwait(false);
        }

        var candidateOccupants = State.Transits.Values
            .Where(transit => transit.Location == "dp2" ||
                transit.XrayOwnership == XrayOwnershipPhase.MainLineReturned)
            .OrderBy(transit => transit.TransitId.Value, StringComparer.Ordinal)
            .Take(snapshot.Dp2OccupancyCount)
            .ToArray();
        var trackedOccupants = candidateOccupants
            .Select(transit => transit.TransitId)
            .ToImmutableHashSet();
        if (snapshot.Dp2OccupancyCount > 0 || trackedOccupants.Count > 0)
        {
            await ApplyTransitionAsync(
                IntegratedLineControl.SetDp2Occupancy(
                    State,
                    trackedOccupants,
                    snapshot.Dp2OccupancyCount,
                    snapshot.Dp2OccupancyConsistent,
                    snapshot.ObservedAt),
                cancellationToken).ConfigureAwait(false);
            if (trackedOccupants.Count == snapshot.Dp2OccupancyCount)
            {
                var transits = State.Transits;
                foreach (var transit in candidateOccupants)
                {
                    transits = transits.SetItem(transit.TransitId, transit with { Location = "dp2" });
                }
                await ApplyTransitionAsync(new IntegratedLineTransition(
                    State with { Transits = transits },
                    [new DomainEvent("Dp2OccupantsDerived", trackedOccupants.Count.ToString(), snapshot.ObservedAt)],
                    []), cancellationToken).ConfigureAwait(false);
                await EnsureDp2CommandAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        Dp2SurfaceDecision? confirmation = snapshot switch
        {
            { ReleaseConfirmation: true, InspectionConfirmation: false, HoldConfirmation: false } => Dp2SurfaceDecision.Release,
            { ReleaseConfirmation: false, InspectionConfirmation: true, HoldConfirmation: false } => Dp2SurfaceDecision.Inspection,
            { ReleaseConfirmation: false, InspectionConfirmation: false, HoldConfirmation: true } => Dp2SurfaceDecision.Hold,
            _ => null,
        };
        if (confirmation is { } decision)
        {
            await ApplyTransitionAsync(
                IntegratedLineControl.ConfirmDp2PhysicalOutcome(State, decision, snapshot.ObservedAt),
                cancellationToken).ConfigureAwait(false);
            await ConfirmPhysicalEffectAsync(decision, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ConfirmPhysicalEffectAsync(
        Dp2SurfaceDecision decision,
        CancellationToken cancellationToken)
    {
        var commandKind = decision switch
        {
            Dp2SurfaceDecision.Release => "Dp2Release",
            Dp2SurfaceDecision.Inspection => "Dp2Inspection",
            Dp2SurfaceDecision.Hold => "Dp2Hold",
            _ => throw new ArgumentOutOfRangeException(nameof(decision)),
        };
        var effect = (await _transitionStore.LoadRecoverySetAsync(
                _profile.LineId, Lease.Epoch, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(candidate => candidate.CommandKind == commandKind &&
                candidate.Status == PhysicalEffectStatus.DeviceAcknowledged);
        if (effect is null)
        {
            return;
        }
        var at = _timeProvider.GetUtcNow();
        if (await _transitionStore.AdvanceEffectAsync(
                effect.EffectId, effect.OwnerEpoch, PhysicalEffectStatus.DeviceAcknowledged,
                PhysicalEffectStatus.PhysicallyObserved, at, cancellationToken).ConfigureAwait(false))
        {
            await _transitionStore.AdvanceEffectAsync(
                effect.EffectId, effect.OwnerEpoch, PhysicalEffectStatus.PhysicallyObserved,
                PhysicalEffectStatus.Confirmed, at, cancellationToken).ConfigureAwait(false);
            await ApplyTransitionAsync(
                IntegratedLineControl.RecordEffectStatus(State, effect.EffectId, PhysicalEffectStatus.Confirmed, at),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ReconcileUncertainModbusAsync(
        PhysicalEffect effect,
        CancellationToken cancellationToken)
    {
        var acknowledgement = await ReadLineAcknowledgementAsync(cancellationToken).ConfigureAwait(false);
        if (acknowledgement.CommandSeen && acknowledgement.OwnerEpoch == effect.OwnerEpoch &&
            acknowledgement.CommandSequence == effect.CommandSequence &&
            acknowledgement.Status is IntegratedAcknowledgementStatus.Accepted or IntegratedAcknowledgementStatus.Completed)
        {
            await _transitionStore.AdvanceEffectAsync(
                effect.EffectId, effect.OwnerEpoch, effect.Status,
                PhysicalEffectStatus.DeviceAcknowledged, _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            await _mailbox.Writer.WriteAsync(
                new EffectLifecycleReceived(effect.EffectId, PhysicalEffectStatus.DeviceAcknowledged),
                cancellationToken).ConfigureAwait(false);
            return;
        }
        await _mailbox.Writer.WriteAsync(new ReconciliationRequested("modbus-dispatch-uncertain"), cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task EnsureXrayProgressAsync(TransitId transitId, CancellationToken cancellationToken)
    {
        if (!State.Transits.TryGetValue(transitId, out var transit) ||
            transit.XrayOwnership == XrayOwnershipPhase.HandoffReconciliationRequired)
        {
            return;
        }
        if (transit.XrayOwnership == XrayOwnershipPhase.XrayOperationActive)
        {
            if (!HasEffect(transitId, "XrayAcquisition"))
            {
                await EnqueueEffectIfMissingAsync(transit, "XrayAcquisition", cancellationToken).ConfigureAwait(false);
                return;
            }
            if (EffectAcknowledged(transitId, "XrayAcquisition") && !HasEffect(transitId, "XrayClear"))
            {
                await EnqueueEffectIfMissingAsync(transit, "XrayClear", cancellationToken).ConfigureAwait(false);
                return;
            }
            if (EffectAcknowledged(transitId, "XrayClear") && !HasEffect(transitId, "XrayReturn"))
            {
                await EnqueueEffectIfMissingAsync(transit, "XrayReturn", cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task EnsureDp2CommandAsync(CancellationToken cancellationToken)
    {
        if (!State.SurfaceOccupancy.TryGetValue("dp2", out var occupants) || occupants.Count == 0)
        {
            return;
        }
        var decision = IntegratedLineControl.EvaluateDp2(State);
        var kind = decision switch
        {
            Dp2SurfaceDecision.Release => "Dp2Release",
            Dp2SurfaceDecision.Inspection => "Dp2Inspection",
            Dp2SurfaceDecision.Hold => "Dp2Hold",
            _ => throw new ArgumentOutOfRangeException(nameof(decision)),
        };
        if (State.CommandLedger.Values.Any(entry => entry.CommandKind == kind && entry.TransitId is null))
        {
            return;
        }
        var effect = NewEffect(kind, transit: null);
        await ApplyTransitionAsync(
            IntegratedLineControl.EnqueueEffect(State, effect, _timeProvider.GetUtcNow()),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task EnqueueEffectIfMissingAsync(
        TransitState transit,
        string kind,
        CancellationToken cancellationToken)
    {
        if (HasEffect(transit.TransitId, kind))
        {
            return;
        }
        var effect = NewEffect(kind, transit);
        await ApplyTransitionAsync(
            IntegratedLineControl.EnqueueEffect(State, effect, _timeProvider.GetUtcNow()),
            cancellationToken).ConfigureAwait(false);
    }

    private PhysicalEffect NewEffect(string kind, TransitState? transit)
    {
        var identity = $"{_profile.LineId}:{transit?.TransitId.Value ?? "surface"}:{kind}:{Lease.Epoch}";
        var identityHash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        var effectId = new Guid(identityHash.AsSpan(0, 16));
        var payload = transit?.PostalItemIdentifier?.Canonical ?? $"{_profile.LineId}:dp2";
        var payloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        var sequence = State.CommandLedger.Count == 0
            ? 1
            : checked(State.CommandLedger.Values.Max(entry => entry.CommandSequence) + 1);
        return new PhysicalEffect(
            effectId,
            Lease.Epoch,
            sequence,
            payloadHash,
            kind,
            transit?.TransitId,
            State.AggregateRevision,
            PhysicalEffectStatus.Pending);
    }

    private bool HasEffect(TransitId transitId, string kind) => State.CommandLedger.Values.Any(entry =>
        entry.TransitId == transitId && entry.CommandKind == kind);

    private bool EffectAcknowledged(TransitId transitId, string kind) => State.CommandLedger.Values.Any(entry =>
        entry.TransitId == transitId && entry.CommandKind == kind &&
        entry.Status is PhysicalEffectStatus.DeviceAcknowledged or
            PhysicalEffectStatus.PhysicallyObserved or
            PhysicalEffectStatus.Confirmed);

    private Task<ReadIntegratedSnapshotOutcome> ReadLineSnapshotAsync(CancellationToken cancellationToken) =>
        _profile.PostalSortingEnabled
            ? _modbusV3.ReadCoherentLineSnapshotAsync(cancellationToken)
            : _modbus.ReadCoherentSnapshotAsync(cancellationToken);

    private Task<IntegratedDispatchOutcome> WriteLineCommandAsync(
        PhysicalEffect effect,
        IntegratedCommandKind kind,
        CancellationToken cancellationToken) => _profile.PostalSortingEnabled
        ? _modbusV3.WriteLineCommandAsync(effect, kind, cancellationToken)
        : _modbus.WriteCommandAsync(effect, kind, cancellationToken);

    private Task<IntegratedCommandAcknowledgement> ReadLineAcknowledgementAsync(
        CancellationToken cancellationToken) => _profile.PostalSortingEnabled
        ? _modbusV3.ReadLineAcknowledgementAsync(cancellationToken)
        : _modbus.ReadAcknowledgementAsync(cancellationToken);

    private async Task<bool> ApplyTransitionAsync(
        IntegratedLineTransition transition,
        CancellationToken cancellationToken)
    {
        var current = State;
        var outcome = await _transitionStore.CommitAsync(new TransitionRequest(
            _profile.LineId,
            current.AggregateRevision,
            Lease.Epoch,
            transition.Snapshot,
            transition.Events,
            transition.PendingEffects), _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        switch (outcome)
        {
            case TransitionCommitted(var revision):
                _state = transition.Snapshot with { AggregateRevision = revision, LineOwnerEpoch = Lease.Epoch };
                return true;
            case TransitionRevisionConflict:
                _state = await _transitionStore.LoadAsync(_profile.LineId, cancellationToken).ConfigureAwait(false)
                    ?? current with { Mode = LineOperationalMode.Reconciling };
                return false;
            case TransitionOwnershipLost:
                _leaseOwned = false;
                await _ownershipLifetime.CancelAsync().ConfigureAwait(false);
                return false;
            case null:
                throw new InvalidOperationException("Invalid transition outcome.");
        }
    }

    private async Task<bool> MigrationsReadyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var pending = await context.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false);
            return !pending.Any();
        }
        catch (Exception error) when (error is Npgsql.NpgsqlException or InvalidOperationException)
        {
            return false;
        }
    }

    private void SetMatrixReady(string role, bool value)
    {
        if (role == "decisions")
        {
            _matrixDecisionReady = value;
        }
        else
        {
            _matrixEvidenceReady = value;
        }
    }

    private static Channel<T> Bounded<T>(int capacity, bool singleReader) => Channel.CreateBounded<T>(
        new BoundedChannelOptions(capacity)
        {
            SingleReader = singleReader,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false,
        });

    private static async Task WaitForStopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
    }

    private static PhysicalEffect ToPhysicalEffect(RecoverableEffect effect) => new(
        effect.EffectId,
        effect.OwnerEpoch,
        effect.CommandSequence,
        effect.PayloadHash,
        effect.CommandKind,
        effect.TransitId,
        effect.ExpectedSnapshotRevision,
        PhysicalEffectStatus.Claimed);

    private static XrayOperationKind ParseXrayOperationKind(string value) => value switch
    {
        "XrayHandoff" => XrayOperationKind.Handoff,
        "XrayAcquisition" => XrayOperationKind.Acquisition,
        "XrayClear" => XrayOperationKind.Clear,
        "XrayReturn" => XrayOperationKind.Return,
        _ => throw new InvalidOperationException($"Unsupported X-ray effect {value}."),
    };

    private LineAggregate State => _state ?? throw new InvalidOperationException("Line state has not been loaded.");

    private LineLease Lease => _lease ?? throw new InvalidOperationException("Line lease has not been acquired.");
}

internal sealed record RegistrationJob(
    string RequestId,
    long SourceRevision,
    DateTimeOffset SnapshotAt,
    ImmutableArray<TransitId> TransitIds,
    ImmutableArray<PostalItemIdentifier> Candidates);

internal union IntegratedMailboxMessage(
    TrackTransitRequested,
    LineSnapshotReceived,
    RegistrationLookupReceived,
    CustomsPollReceived,
    MatrixInputReceived,
    SerialOperationReceived,
    EffectLifecycleReceived,
    ReconciliationRequested,
    PostalAuthorizationRequested,
    ReleasedHandoffSeedRequested,
    PostalAdmissionRequested);

internal sealed record TrackTransitRequested(
    IntegratedTransitRequest Request,
    TaskCompletionSource<bool> Completion);

internal sealed record LineSnapshotReceived(ReadIntegratedSnapshotOutcome Outcome);

internal sealed record RegistrationLookupReceived(RegistrationJob Job, RegistrationLookupOutcome Outcome);

internal sealed record CustomsPollReceived(CustomsPollOutcome Outcome);

internal sealed record MatrixInputReceived(string Role, ReadMatrixMessageOutcome Outcome);

internal sealed record SerialOperationReceived(RecoverableEffect Effect, XrayOperationResult Result);

internal sealed record EffectLifecycleReceived(Guid EffectId, PhysicalEffectStatus Status);

internal sealed record ReconciliationRequested(string Reason);

internal sealed record PostalAuthorizationRequested(
    PostalAuthorizationRequest Request,
    TaskCompletionSource<PostalAuthorizationResult> Completion);

internal sealed record ReleasedHandoffSeedRequested(
    ReleasedHandoffSeedRequest Request,
    TaskCompletionSource<bool> Completion);

internal sealed record PostalAdmissionRequested(
    PostalLineAdmissionCommand Request,
    TaskCompletionSource<PostalLineAdmissionResult> Completion);
