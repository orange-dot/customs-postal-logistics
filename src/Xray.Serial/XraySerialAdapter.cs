using CustomsPostalLogistics.Xray.Contracts;
using CustomsPostalLogistics.Xray.Runtime;

namespace CustomsPostalLogistics.Xray.Serial;

public sealed class XraySerialAdapter : IXrayEquipmentPort, IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly XraySerialOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly bool _leaveOpen;
    private readonly SemaphoreSlim _readGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public XraySerialAdapter(
        Stream stream,
        XraySerialOptions options,
        TimeProvider timeProvider,
        bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (!stream.CanRead || !stream.CanWrite)
        {
            throw new ArgumentException("X-ray serial stream must be readable and writable.", nameof(stream));
        }
        options.Validate();
        _stream = stream;
        _options = options;
        _timeProvider = timeProvider;
        _leaveOpen = leaveOpen;
    }

    public async Task<WriteXrayCommandOutcome> WriteAsync(
        XrayEquipmentCommand command,
        CancellationToken cancellationToken)
    {
        XraySerialBody? body;
        byte kind;
        switch (command)
        {
            case AcquireXray(var correlation):
                if (correlation.Id.Value == Guid.Empty || string.IsNullOrWhiteSpace(correlation.StudyReference.Value))
                {
                    return new XrayCommandInvalid("invalid-acquisition-correlation");
                }
                kind = XraySerialWire.AcquireRequest;
                body = new XraySerialBody(
                    correlation.Id.Value.ToString("N"),
                    correlation.StudyReference.Value,
                    null,
                    null);
                break;
            case ClearXray(var correlationId):
                if (correlationId.Value == Guid.Empty)
                {
                    return new XrayCommandInvalid("invalid-clear-correlation");
                }
                kind = XraySerialWire.ClearRequest;
                body = new XraySerialBody(correlationId.Value.ToString("N"), null, null, null);
                break;
            case null:
                return new XrayCommandInvalid("invalid-default-command");
        }

        try
        {
            using var timeout = new CancellationTokenSource(_options.OperationTimeout, _timeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            await _writeGate.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                await XraySerialWire.WriteAsync(
                    _stream,
                    _options.DeviceAddress,
                    _options.MaxPayloadBytes,
                    kind,
                    body,
                    linked.Token).ConfigureAwait(false);
                await _stream.FlushAsync(linked.Token).ConfigureAwait(false);
                return new XrayCommandWritten();
            }
            finally
            {
                _writeGate.Release();
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new XrayCommandWriteTimedOut(_options.OperationTimeout);
        }
        catch (XraySerialProtocolException error)
        {
            return new XrayCommandInvalid(error.Code);
        }
        catch (IOException)
        {
            return new XrayCommandDisconnected();
        }
        catch (ObjectDisposedException)
        {
            return new XrayCommandDisconnected();
        }
    }

    public async Task<ReadXrayMessageOutcome> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = new CancellationTokenSource(_options.OperationTimeout, _timeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            await _readGate.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var frame = await XraySerialWire.ReadAsync(
                    _stream,
                    _options.DeviceAddress,
                    _options.MaxPayloadBytes,
                    linked.Token).ConfigureAwait(false);
                return Map(frame, _timeProvider.GetUtcNow());
            }
            finally
            {
                _readGate.Release();
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new XrayMessageReadTimedOut(_options.OperationTimeout);
        }
        catch (XraySerialProtocolException error)
        {
            return new XrayMessageInvalidFrame(error.Code);
        }
        catch (EndOfStreamException)
        {
            return new XrayMessageDisconnected();
        }
        catch (IOException)
        {
            return new XrayMessageDisconnected();
        }
        catch (ObjectDisposedException)
        {
            return new XrayMessageDisconnected();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _readGate.Dispose();
        _writeGate.Dispose();
        if (!_leaveOpen)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static ReadXrayMessageOutcome Map(XraySerialFrame frame, DateTimeOffset observedAt)
    {
        var body = frame.Body;
        return frame.Kind switch
        {
            XraySerialWire.Ready => new XrayMessageRead(new XrayStationReady(observedAt)),
            XraySerialWire.AcquisitionAccepted => MapAcquisition(body, observedAt),
            XraySerialWire.ItemDisplayed => MapDisplay(body, observedAt),
            XraySerialWire.EvidenceReady => MapEvidence(body, observedAt),
            XraySerialWire.ItemCleared => MapClear(body, observedAt),
            XraySerialWire.DeviceBusy => MapBusy(body, observedAt),
            XraySerialWire.DeviceFault => string.IsNullOrWhiteSpace(body.Code)
                ? new XrayMessageInvalidFrame("device-fault-missing-code")
                : new XrayMessageRead(new XrayDeviceFaulted(body.Code, observedAt)),
            _ => new XrayMessageInvalidFrame($"unsupported-kind-{frame.Kind:x2}"),
        };
    }

    private static ReadXrayMessageOutcome MapAcquisition(XraySerialBody body, DateTimeOffset observedAt) =>
        TryCorrelation(body.CorrelationId, out var correlationId) && !string.IsNullOrWhiteSpace(body.StudyReference)
            ? new XrayMessageRead(new XrayAcquisitionAccepted(
                correlationId,
                new XrayStudyReference(body.StudyReference),
                observedAt))
            : new XrayMessageInvalidFrame("invalid-acquisition-accepted");

    private static ReadXrayMessageOutcome MapDisplay(XraySerialBody body, DateTimeOffset observedAt) =>
        TryCorrelation(body.CorrelationId, out var correlationId)
            ? new XrayMessageRead(new XrayItemDisplayed(correlationId, observedAt))
            : new XrayMessageInvalidFrame("invalid-item-displayed");

    private static ReadXrayMessageOutcome MapEvidence(XraySerialBody body, DateTimeOffset observedAt) =>
        TryCorrelation(body.CorrelationId, out var correlationId) && !string.IsNullOrWhiteSpace(body.EvidenceReference)
            ? new XrayMessageRead(new XrayEvidenceAvailable(
                correlationId,
                new XrayEvidenceReference(body.EvidenceReference),
                observedAt))
            : new XrayMessageInvalidFrame("invalid-evidence-ready");

    private static ReadXrayMessageOutcome MapClear(XraySerialBody body, DateTimeOffset observedAt) =>
        TryCorrelation(body.CorrelationId, out var correlationId)
            ? new XrayMessageRead(new XrayItemCleared(correlationId, observedAt))
            : new XrayMessageInvalidFrame("invalid-item-cleared");

    private static ReadXrayMessageOutcome MapBusy(XraySerialBody body, DateTimeOffset observedAt)
    {
        if (string.IsNullOrWhiteSpace(body.CorrelationId))
        {
            return new XrayMessageRead(new XrayDeviceBusy(null, observedAt));
        }
        return TryCorrelation(body.CorrelationId, out var correlationId)
            ? new XrayMessageRead(new XrayDeviceBusy(correlationId, observedAt))
            : new XrayMessageInvalidFrame("invalid-device-busy");
    }

    private static bool TryCorrelation(string? value, out XrayCorrelationId correlationId)
    {
        if (Guid.TryParseExact(value, "N", out var parsed))
        {
            correlationId = new XrayCorrelationId(parsed);
            return true;
        }
        correlationId = default;
        return false;
    }
}
