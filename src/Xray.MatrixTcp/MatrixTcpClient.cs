using System.Net.Sockets;
using System.Text.Json;
using CustomsPostalLogistics.Xray.Contracts;
using CustomsPostalLogistics.Xray.Runtime;

namespace CustomsPostalLogistics.Xray.MatrixTcp;

public sealed class MatrixTcpClient : IMatrixMessagePort, IAsyncDisposable
{
    private readonly MatrixTcpOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TcpClient? _client;
    private NetworkStream? _stream;

    public MatrixTcpClient(MatrixTcpOptions options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        options.Validate();
        _options = options;
        _timeProvider = timeProvider;
    }

    public async Task ConnectAndSubscribeAsync(
        MatrixMessageId subscriptionId,
        DateTimeOffset sourceTime,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(subscriptionId.Value))
        {
            throw new ArgumentException("Subscription identity is required.", nameof(subscriptionId));
        }
        using var timeout = new CancellationTokenSource(_options.OperationTimeout, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            ResetConnection();
            var client = new TcpClient();
            try
            {
                await client.ConnectAsync(_options.Host, _options.Port, linked.Token).ConfigureAwait(false);
                _client = client;
                _stream = client.GetStream();
                var envelope = new MatrixEnvelope(
                    "matrix-synthetic-v1",
                    "subscribe",
                    RoleName(_options.Role),
                    subscriptionId.Value,
                    null,
                    sourceTime.ToUniversalTime().ToString("O"),
                    JsonSerializer.SerializeToElement(new { mode = "stream" }));
                await MatrixTcpWire.WriteAsync(_stream, envelope, _options.MaxFrameBytes, linked.Token).ConfigureAwait(false);
            }
            catch
            {
                client.Dispose();
                ResetConnection();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReadMatrixMessageOutcome> ReadAsync(CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(_options.OperationTimeout, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new MatrixMessageReadTimedOut(_options.OperationTimeout);
        }

        try
        {
            try
            {
                var stream = _stream ?? throw new IOException("Matrix stream is disconnected.");
                var envelope = await MatrixTcpWire.ReadAsync(stream, _options.MaxFrameBytes, linked.Token).ConfigureAwait(false);
                return Map(envelope);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                ResetConnection();
                return new MatrixMessageReadTimedOut(_options.OperationTimeout);
            }
            catch (OperationCanceledException)
            {
                ResetConnection();
                throw;
            }
            catch (MatrixProtocolException error)
            {
                ResetConnection();
                return new MatrixMessageInvalidFrame(error.Code);
            }
            catch (IOException)
            {
                ResetConnection();
                return new MatrixMessageDisconnected();
            }
            catch (SocketException)
            {
                ResetConnection();
                return new MatrixMessageDisconnected();
            }
            catch (ObjectDisposedException)
            {
                ResetConnection();
                return new MatrixMessageDisconnected();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        ResetConnection();
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }

    private ReadMatrixMessageOutcome Map(MatrixEnvelope envelope)
    {
        if (envelope.Version != "matrix-synthetic-v1")
        {
            return new MatrixMessageInvalidFrame("unsupported-version");
        }
        if (envelope.Role != RoleName(_options.Role))
        {
            return new MatrixMessageInvalidFrame("subscription-role-mismatch");
        }
        if (string.IsNullOrWhiteSpace(envelope.MessageId) ||
            !DateTimeOffset.TryParse(envelope.SourceTime, out var sourceTime))
        {
            return new MatrixMessageInvalidFrame("invalid-message-metadata");
        }
        var correlation = ParseCorrelation(envelope.CorrelationId, out var invalidCorrelation);
        if (invalidCorrelation)
        {
            return new MatrixMessageInvalidFrame("invalid-correlation-identity");
        }
        var study = ReadOptionalString(envelope.Body, "studyReference");
        XrayStudyReference? studyReference = string.IsNullOrWhiteSpace(study)
            ? null
            : new XrayStudyReference(study);
        var messageId = new MatrixMessageId(envelope.MessageId);

        return envelope.Kind switch
        {
            "decision" when _options.Role == MatrixSubscriptionRole.Decisions =>
                MapDecision(messageId, correlation, studyReference, sourceTime, envelope.Body),
            "evidence-reference" when _options.Role == MatrixSubscriptionRole.Evidence =>
                MapEvidence(messageId, correlation, studyReference, sourceTime, envelope.Body),
            "decision" or "evidence-reference" => new MatrixMessageInvalidFrame("subscription-role-mismatch"),
            _ => new MatrixMessageUnsupportedKind(envelope.Kind),
        };
    }

    private static ReadMatrixMessageOutcome MapDecision(
        MatrixMessageId messageId,
        XrayCorrelationId? correlationId,
        XrayStudyReference? studyReference,
        DateTimeOffset sourceTime,
        JsonElement body)
    {
        var decision = ReadOptionalString(body, "decision") switch
        {
            "advisory_positive" => MatrixDecisionCode.AdvisoryPositive,
            "review" => MatrixDecisionCode.ReviewRequired,
            "restrictive" => MatrixDecisionCode.Restrictive,
            _ => (MatrixDecisionCode?)null,
        };
        return decision is { } parsed
            ? new MatrixMessageRead(new MatrixDecisionReceived(
                messageId,
                correlationId,
                studyReference,
                parsed,
                sourceTime))
            : new MatrixMessageInvalidFrame("invalid-decision-body");
    }

    private static ReadMatrixMessageOutcome MapEvidence(
        MatrixMessageId messageId,
        XrayCorrelationId? correlationId,
        XrayStudyReference? studyReference,
        DateTimeOffset sourceTime,
        JsonElement body)
    {
        var reference = ReadOptionalString(body, "reference");
        return string.IsNullOrWhiteSpace(reference)
            ? new MatrixMessageInvalidFrame("invalid-evidence-body")
            : new MatrixMessageRead(new MatrixEvidenceReceived(
                messageId,
                correlationId,
                studyReference,
                new XrayEvidenceReference(reference),
                sourceTime));
    }

    private static XrayCorrelationId? ParseCorrelation(string? value, out bool invalid)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            invalid = false;
            return null;
        }
        invalid = !Guid.TryParseExact(value, "N", out var parsed);
        return invalid ? null : new XrayCorrelationId(parsed);
    }

    private static string? ReadOptionalString(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object &&
        body.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string RoleName(MatrixSubscriptionRole role) => role switch
    {
        MatrixSubscriptionRole.Decisions => "decisions",
        MatrixSubscriptionRole.Evidence => "evidence",
        _ => throw new InvalidOperationException("Unknown Matrix subscription role."),
    };

    private void ResetConnection()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
    }
}
