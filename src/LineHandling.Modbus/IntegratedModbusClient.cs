using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using CustomsPostalLogistics.LineHandling.Runtime;

namespace CustomsPostalLogistics.LineHandling.Modbus;

public sealed class IntegratedModbusClient : IAsyncDisposable
{
    private const ushort CommandStart = 100;
    private const ushort AcknowledgementStart = 100;
    private const ushort SnapshotStart = 200;
    private const ushort SnapshotRegisterCount = 34;
    private const int MaximumCandidates = 4;

    private readonly IntegratedModbusOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _session = new(1, 1);
    private TcpClient? _client;
    private NetworkStream? _stream;
    private ushort _transactionId;

    public IntegratedModbusClient(IntegratedModbusOptions options, TimeProvider timeProvider)
    {
        options.Validate();
        _options = options;
        _timeProvider = timeProvider;
    }

    public async Task<ReadIntegratedSnapshotOutcome> ReadCoherentSnapshotAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return await InSessionAsync(async token =>
            {
                var first = await ReadRegistersAsync(SnapshotStart, SnapshotRegisterCount, token).ConfigureAwait(false);
                var second = await ReadRegistersAsync(SnapshotStart, SnapshotRegisterCount, token).ConfigureAwait(false);
                var firstEpoch = ReadUInt64(first, 0);
                var firstSequence = ReadUInt64(first, 4);
                if (firstEpoch != ReadUInt64(second, 0) ||
                    firstSequence != ReadUInt64(second, 4) ||
                    firstSequence % 2 != 0)
                {
                    return (ReadIntegratedSnapshotOutcome)new IntegratedSnapshotTorn();
                }

                var candidateCount = first[13];
                if (first[14] != 0 || candidateCount > MaximumCandidates)
                {
                    return new IntegratedCandidateOverflow(candidateCount);
                }

                var candidates = Enumerable.Range(0, candidateCount)
                    .Select(index => ReadUInt64(first, 15 + index * 4))
                    .ToImmutableArray();
                var flags = first[31];
                var confirmation = first[33];
                var observedAt = _timeProvider.GetUtcNow();
                var snapshot = new CoherentLineSnapshot(
                    firstEpoch,
                    firstSequence,
                    checked((long)ReadUInt64(first, 8)),
                    observedAt - TimeSpan.FromMilliseconds(first[12]),
                    candidates,
                    CandidateOverflow: false,
                    XrayUpstreamBoundary: (flags & 1) != 0,
                    XrayDownstreamBoundary: (flags & 2) != 0,
                    Dp2OccupancyCount: first[32],
                    Dp2OccupancyConsistent: (flags & 4) != 0,
                    ReleaseConfirmation: confirmation == 1,
                    InspectionConfirmation: confirmation == 2,
                    HoldConfirmation: confirmation == 3);
                return new IntegratedSnapshotRead(snapshot);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new IntegratedSnapshotTimedOut();
        }
        catch (IntegratedModbusProtocolException error)
        {
            return new IntegratedSnapshotInvalid(error.Code);
        }
        catch (Exception error) when (error is IOException or SocketException)
        {
            return new IntegratedSnapshotDisconnected();
        }
    }

    public async Task<IntegratedDispatchOutcome> WriteCommandAsync(
        PhysicalEffect effect,
        IntegratedCommandKind commandKind,
        CancellationToken cancellationToken)
    {
        if (effect.Status is not PhysicalEffectStatus.Claimed ||
            effect.OwnerEpoch <= 0 || effect.CommandSequence <= 0)
        {
            return new IntegratedCommandRejected("effect-not-claimed");
        }

        var values = new ushort[18];
        WriteUInt64(values, 0, checked((ulong)effect.OwnerEpoch));
        WriteUInt64(values, 4, checked((ulong)effect.CommandSequence));
        WriteUInt64(values, 8, StableHash(effect.EffectId.ToString("D")));
        WriteUInt64(values, 12, StableHash(effect.PayloadHash));
        values[16] = (ushort)commandKind;
        values[17] = 1;
        try
        {
            return await InSessionAsync(async token =>
            {
                await WriteRegistersAsync(CommandStart, values, token).ConfigureAwait(false);
                return (IntegratedDispatchOutcome)new IntegratedCommandWritten();
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new IntegratedDispatchUncertain();
        }
        catch (Exception error) when (error is IOException or SocketException)
        {
            return new IntegratedDispatchUncertain();
        }
        catch (IntegratedModbusProtocolException error)
        {
            return new IntegratedCommandRejected(error.Code);
        }
    }

    public Task<IntegratedCommandAcknowledgement> ReadAcknowledgementAsync(CancellationToken cancellationToken) =>
        InSessionAsync(async token =>
        {
            var registers = await ReadRegistersAsync(AcknowledgementStart, 10, token).ConfigureAwait(false);
            return new IntegratedCommandAcknowledgement(
                checked((long)ReadUInt64(registers, 0)),
                checked((long)ReadUInt64(registers, 4)),
                (IntegratedAcknowledgementStatus)registers[8],
                registers[9] == 1);
        }, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _session.WaitAsync().ConfigureAwait(false);
        try
        {
            ResetConnection();
        }
        finally
        {
            _session.Release();
            _session.Dispose();
        }
    }

    private async Task<T> InSessionAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(_options.OperationTimeout, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        await _session.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await EnsureConnectedAsync(linked.Token).ConfigureAwait(false);
            return await action(linked.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException)
        {
            ResetConnection();
            throw;
        }
        finally
        {
            _session.Release();
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_client is { Connected: true } && _stream is not null)
        {
            return;
        }

        ResetConnection();
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(_options.Host, _options.Port, cancellationToken).ConfigureAwait(false);
            _client = client;
            _stream = client.GetStream();
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task<ushort[]> ReadRegistersAsync(
        ushort address,
        ushort count,
        CancellationToken cancellationToken)
    {
        var pdu = new byte[5];
        pdu[0] = 4;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3), count);
        var response = await ExchangeAsync(pdu, cancellationToken).ConfigureAwait(false);
        if (response.Length != 2 + count * 2 || response[0] != 4 || response[1] != count * 2)
        {
            throw new IntegratedModbusProtocolException("invalid-register-response");
        }

        var registers = new ushort[count];
        for (var index = 0; index < registers.Length; index++)
        {
            registers[index] = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(2 + index * 2));
        }
        return registers;
    }

    private async Task WriteRegistersAsync(
        ushort address,
        ushort[] values,
        CancellationToken cancellationToken)
    {
        var pdu = new byte[6 + values.Length * 2];
        pdu[0] = 16;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3), checked((ushort)values.Length));
        pdu[5] = checked((byte)(values.Length * 2));
        for (var index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(6 + index * 2), values[index]);
        }

        var response = await ExchangeAsync(pdu, cancellationToken).ConfigureAwait(false);
        if (response.Length != 5 || response[0] != 16 ||
            BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(1)) != address ||
            BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(3)) != values.Length)
        {
            throw new IntegratedModbusProtocolException("invalid-write-response");
        }
    }

    private async Task<byte[]> ExchangeAsync(byte[] pdu, CancellationToken cancellationToken)
    {
        var stream = _stream ?? throw new IOException("Modbus session is unavailable.");
        var transactionId = unchecked(++_transactionId);
        var header = new byte[7];
        BinaryPrimitives.WriteUInt16BigEndian(header, transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), checked((ushort)(pdu.Length + 1)));
        header[6] = _options.UnitId;
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(pdu, cancellationToken).ConfigureAwait(false);
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (BinaryPrimitives.ReadUInt16BigEndian(header) != transactionId ||
            BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2)) != 0 ||
            header[6] != _options.UnitId)
        {
            throw new IntegratedModbusProtocolException("response-header-mismatch");
        }

        var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
        if (length is < 2 or > 254)
        {
            throw new IntegratedModbusProtocolException("invalid-response-length");
        }
        var response = new byte[length - 1];
        await stream.ReadExactlyAsync(response, cancellationToken).ConfigureAwait(false);
        if ((response[0] & 0x80) != 0)
        {
            if (response.Length != 2)
            {
                throw new IntegratedModbusProtocolException("malformed-modbus-exception");
            }
            throw new IntegratedModbusProtocolException($"modbus-exception-{response[1]:X2}");
        }
        if (response[0] != pdu[0])
        {
            throw new IntegratedModbusProtocolException("response-function-mismatch");
        }
        return response;
    }

    private void ResetConnection()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
    }

    private static ulong ReadUInt64(ushort[] registers, int offset)
    {
        ulong value = 0;
        for (var index = 0; index < 4; index++)
        {
            value = value << 16 | registers[offset + index];
        }
        return value;
    }

    private static void WriteUInt64(ushort[] registers, int offset, ulong value)
    {
        for (var index = 0; index < 4; index++)
        {
            registers[offset + index] = (ushort)((value >> (48 - index * 16)) & 0xffff);
        }
    }

    private static ulong StableHash(string value) =>
        BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed class IntegratedModbusProtocolException(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }
}
