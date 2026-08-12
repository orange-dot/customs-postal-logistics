using CustomsPostalLogistics.Xray.Contracts;

namespace CustomsPostalLogistics.Xray.Serial;

public sealed record XrayV2SerialOptions(int MaxPayloadBytes, TimeSpan OperationTimeout)
{
    public void Validate()
    {
        if (MaxPayloadBytes is <= 0 or > 2048 || OperationTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentException("X-ray serial v2 options are invalid.");
        }
    }
}

public sealed record XrayV2OperationCommand(
    XrayOperationId OperationId,
    string PayloadHash,
    long LineOwnerEpoch,
    XrayOperationKind OperationKind);

public union XrayV2ExchangeOutcome(
    XrayV2ResultReceived,
    XrayV2DispatchUncertain,
    XrayV2Disconnected,
    XrayV2InvalidResponse);

public sealed record XrayV2ResultReceived(XrayOperationResult Result);

public sealed record XrayV2DispatchUncertain;

public sealed record XrayV2Disconnected;

public sealed record XrayV2InvalidResponse(string Code);

public sealed class XrayV2SerialAdapter : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly XrayV2SerialOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly bool _leaveOpen;
    private readonly SemaphoreSlim _session = new(1, 1);

    public XrayV2SerialAdapter(
        Stream stream,
        XrayV2SerialOptions options,
        TimeProvider timeProvider,
        bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (!stream.CanRead || !stream.CanWrite)
        {
            throw new ArgumentException("X-ray v2 stream must be readable and writable.", nameof(stream));
        }
        options.Validate();
        _stream = stream;
        _options = options;
        _timeProvider = timeProvider;
        _leaveOpen = leaveOpen;
    }

    public Task<XrayV2ExchangeOutcome> ExecuteAsync(
        XrayV2OperationCommand command,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.PayloadHash) || command.LineOwnerEpoch <= 0)
        {
            return Task.FromResult<XrayV2ExchangeOutcome>(new XrayV2InvalidResponse("invalid-operation-command"));
        }

        var request = new XrayV2WireMessage(
            XrayV2Wire.OperationRequest,
            command.OperationId.Value,
            command.PayloadHash,
            DeviceEpoch: 0,
            command.LineOwnerEpoch,
            ToWire(command.OperationKind),
            Status: null,
            Code: null);
        return ExchangeAsync(request, dispatchMayBeUncertain: true, cancellationToken);
    }

    public Task<XrayV2ExchangeOutcome> GetStatusAsync(
        XrayOperationId operationId,
        long expectedDeviceEpoch,
        CancellationToken cancellationToken)
    {
        if (expectedDeviceEpoch <= 0)
        {
            return Task.FromResult<XrayV2ExchangeOutcome>(new XrayV2InvalidResponse("invalid-device-epoch"));
        }

        var request = new XrayV2WireMessage(
            XrayV2Wire.StatusRequest,
            operationId.Value,
            PayloadHash: null,
            expectedDeviceEpoch,
            LineOwnerEpoch: 0,
            OperationKind: "get_status",
            Status: null,
            Code: null);
        return ExchangeAsync(request, dispatchMayBeUncertain: false, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _session.Dispose();
        if (!_leaveOpen)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<XrayV2ExchangeOutcome> ExchangeAsync(
        XrayV2WireMessage request,
        bool dispatchMayBeUncertain,
        CancellationToken cancellationToken)
    {
        var writeStarted = false;
        try
        {
            using var timeout = new CancellationTokenSource(_options.OperationTimeout, _timeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            await _session.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                writeStarted = true;
                await XrayV2Wire.WriteAsync(_stream, request, _options.MaxPayloadBytes, linked.Token)
                    .ConfigureAwait(false);
                await _stream.FlushAsync(linked.Token).ConfigureAwait(false);
                var response = await XrayV2Wire.ReadAsync(_stream, _options.MaxPayloadBytes, linked.Token)
                    .ConfigureAwait(false);
                return Map(response);
            }
            finally
            {
                _session.Release();
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return dispatchMayBeUncertain && writeStarted
                ? new XrayV2DispatchUncertain()
                : new XrayV2Disconnected();
        }
        catch (XrayV2ProtocolException error)
        {
            return new XrayV2InvalidResponse(error.Code);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            return dispatchMayBeUncertain && writeStarted
                ? new XrayV2DispatchUncertain()
                : new XrayV2Disconnected();
        }
    }

    private static XrayV2ExchangeOutcome Map(XrayV2WireMessage response)
    {
        if (response.FrameKind != XrayV2Wire.OperationResult ||
            response.DeviceEpoch <= 0 ||
            string.IsNullOrWhiteSpace(response.Status))
        {
            return new XrayV2InvalidResponse("invalid-operation-result");
        }
        if (!TryStatus(response.Status, out var status))
        {
            return new XrayV2InvalidResponse("unsupported-operation-status");
        }
        XrayOperationKind? operationKind = response.OperationKind switch
        {
            "handoff" => XrayOperationKind.Handoff,
            "acquisition" => XrayOperationKind.Acquisition,
            "clear" => XrayOperationKind.Clear,
            "return" => XrayOperationKind.Return,
            "get_status" or null or "" => null,
            _ => null,
        };
        return new XrayV2ResultReceived(new XrayOperationResult(
            new XrayOperationId(response.OperationId),
            response.PayloadHash,
            response.DeviceEpoch,
            response.LineOwnerEpoch,
            operationKind,
            status,
            response.Code));
    }

    private static string ToWire(XrayOperationKind kind) => kind switch
    {
        XrayOperationKind.Handoff => "handoff",
        XrayOperationKind.Acquisition => "acquisition",
        XrayOperationKind.Clear => "clear",
        XrayOperationKind.Return => "return",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static bool TryStatus(string value, out XrayOperationStatus status)
    {
        status = value switch
        {
            "accepted" => XrayOperationStatus.Accepted,
            "completed" => XrayOperationStatus.Completed,
            "not_seen" => XrayOperationStatus.NotSeen,
            "operation_conflict" => XrayOperationStatus.OperationConflict,
            "operation_unknown_after_restart" => XrayOperationStatus.OperationUnknownAfterRestart,
            "device_busy" => XrayOperationStatus.DeviceBusy,
            "device_fault" => XrayOperationStatus.DeviceFault,
            "return_ready" => XrayOperationStatus.ReturnReady,
            "stale_owner_epoch" => XrayOperationStatus.StaleOwnerEpoch,
            _ => default,
        };
        return value is "accepted" or "completed" or "not_seen" or "operation_conflict" or
            "operation_unknown_after_restart" or "device_busy" or "device_fault" or
            "return_ready" or "stale_owner_epoch";
    }
}
