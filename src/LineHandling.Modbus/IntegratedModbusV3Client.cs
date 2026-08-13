using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.LineHandling.Runtime;

namespace CustomsPostalLogistics.LineHandling.Modbus;

public sealed class IntegratedModbusV3Client : IAsyncDisposable
{
    private const ushort CommandStart = 100;
    private const ushort CommandRegisterCount = 20;
    private const ushort AcknowledgementStart = 100;
    private const ushort AcknowledgementRegisterCount = 20;
    private const ushort SnapshotStart = 200;
    private const ushort SnapshotRegisterCount = 45;

    private readonly IntegratedModbusV3Options _options;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _session = new(1, 1);
    private TcpClient? _client;
    private NetworkStream? _stream;
    private ushort _transactionId;

    public IntegratedModbusV3Client(IntegratedModbusV3Options options, TimeProvider timeProvider)
    {
        options.Validate();
        _options = options;
        _timeProvider = timeProvider;
    }

    public Task WritePostalCommandAsync(
        LinePostalEffect effect,
        CancellationToken cancellationToken)
    {
        if (!effect.Claimed || effect.OwnerEpoch <= 0 || effect.CommandSequence <= 0)
        {
            throw new InvalidOperationException("Only an authorized claimed postal effect may be dispatched.");
        }
        var destination = effect.Destination;
        var registers = new ushort[CommandRegisterCount];
        WriteUInt64(registers, 0, checked((ulong)effect.OwnerEpoch));
        WriteUInt64(registers, 4, checked((ulong)effect.CommandSequence));
        WriteUInt64(registers, 8, StableHash(effect.EffectId.ToString("D")));
        WriteUInt64(registers, 12, StableHash(effect.PayloadHash));
        registers[16] = destination.ExceptionRoute ? (ushort)6 : (ushort)5;
        registers[17] = destination.Port;
        registers[18] = destination.ExceptionRoute ? (ushort)1 : (ushort)0;
        registers[19] = 1;
        return InSessionAsync(token => WriteRegistersAsync(CommandStart, registers, token), cancellationToken);
    }

    public async Task<ReadIntegratedSnapshotOutcome> ReadCoherentLineSnapshotAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return await InSessionAsync(async token =>
            {
                var first = await ReadRegistersAsync(SnapshotStart, 34, token).ConfigureAwait(false);
                var second = await ReadRegistersAsync(SnapshotStart, 34, token).ConfigureAwait(false);
                var epoch = ReadUInt64(first, 0);
                var sequence = ReadUInt64(first, 4);
                if (epoch != ReadUInt64(second, 0) || sequence != ReadUInt64(second, 4) || sequence % 2 != 0)
                {
                    return (ReadIntegratedSnapshotOutcome)new IntegratedSnapshotTorn();
                }
                var candidateCount = first[13];
                if (first[14] != 0 || candidateCount > 4)
                {
                    return new IntegratedCandidateOverflow(candidateCount);
                }
                var candidates = Enumerable.Range(0, candidateCount)
                    .Select(index => ReadUInt64(first, 15 + index * 4))
                    .ToImmutableArray();
                var flags = first[31];
                var confirmation = first[33];
                var observedAt = _timeProvider.GetUtcNow();
                return new IntegratedSnapshotRead(new CoherentLineSnapshot(
                    epoch,
                    sequence,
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
                    HoldConfirmation: confirmation == 3));
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new IntegratedSnapshotTimedOut();
        }
        catch (InvalidDataException error)
        {
            return new IntegratedSnapshotInvalid(error.Message);
        }
        catch (Exception error) when (error is IOException or SocketException)
        {
            return new IntegratedSnapshotDisconnected();
        }
    }

    public async Task<IntegratedDispatchOutcome> WriteLineCommandAsync(
        PhysicalEffect effect,
        IntegratedCommandKind commandKind,
        CancellationToken cancellationToken)
    {
        if (effect.Status != PhysicalEffectStatus.Claimed || effect.OwnerEpoch <= 0 || effect.CommandSequence <= 0)
        {
            return new IntegratedCommandRejected("effect-not-claimed");
        }
        var registers = new ushort[CommandRegisterCount];
        WriteUInt64(registers, 0, checked((ulong)effect.OwnerEpoch));
        WriteUInt64(registers, 4, checked((ulong)effect.CommandSequence));
        WriteUInt64(registers, 8, StableHash(effect.EffectId.ToString("D")));
        WriteUInt64(registers, 12, StableHash(effect.PayloadHash));
        registers[16] = (ushort)commandKind;
        registers[19] = 1;
        try
        {
            await InSessionAsync(token => WriteRegistersAsync(CommandStart, registers, token), cancellationToken)
                .ConfigureAwait(false);
            return new IntegratedCommandWritten();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new IntegratedDispatchUncertain();
        }
        catch (Exception error) when (error is IOException or SocketException)
        {
            return new IntegratedDispatchUncertain();
        }
        catch (InvalidDataException error)
        {
            return new IntegratedCommandRejected(error.Message);
        }
    }

    public async Task<IntegratedCommandAcknowledgement> ReadLineAcknowledgementAsync(
        CancellationToken cancellationToken)
    {
        var acknowledgement = await ReadPostalAcknowledgementAsync(cancellationToken).ConfigureAwait(false);
        var status = acknowledgement.Status switch
        {
            IntegratedV3AcknowledgementStatus.None => IntegratedAcknowledgementStatus.None,
            IntegratedV3AcknowledgementStatus.Accepted => IntegratedAcknowledgementStatus.Accepted,
            IntegratedV3AcknowledgementStatus.Completed => IntegratedAcknowledgementStatus.Completed,
            IntegratedV3AcknowledgementStatus.StaleEpoch => IntegratedAcknowledgementStatus.StaleEpoch,
            IntegratedV3AcknowledgementStatus.Conflict => IntegratedAcknowledgementStatus.Conflict,
            IntegratedV3AcknowledgementStatus.Rejected => IntegratedAcknowledgementStatus.Rejected,
            IntegratedV3AcknowledgementStatus.Fault => IntegratedAcknowledgementStatus.Rejected,
            _ => throw new InvalidDataException("Integrated Modbus v3 acknowledgement status is unknown."),
        };
        return new IntegratedCommandAcknowledgement(
            acknowledgement.OwnerEpoch,
            acknowledgement.CommandSequence,
            status,
            acknowledgement.CommandSeen);
    }

    public Task<IntegratedPostalAcknowledgement> ReadPostalAcknowledgementAsync(CancellationToken cancellationToken) =>
        InSessionAsync(async token =>
        {
            var values = await ReadRegistersAsync(
                AcknowledgementStart, AcknowledgementRegisterCount, token).ConfigureAwait(false);
            var exceptionRoute = values[19] == 1;
            return new IntegratedPostalAcknowledgement(
                checked((long)ReadUInt64(values, 0)),
                checked((long)ReadUInt64(values, 4)),
                ReadUInt64(values, 8),
                ReadUInt64(values, 12),
                new LinePostalDestination(values[16], exceptionRoute),
                (IntegratedV3AcknowledgementStatus)values[17],
                values[18] == 1);
        }, cancellationToken);

    public Task<IntegratedPostalSnapshot> ReadPostalSnapshotAsync(CancellationToken cancellationToken) =>
        InSessionAsync(async token =>
        {
            var first = await ReadRegistersAsync(SnapshotStart, SnapshotRegisterCount, token).ConfigureAwait(false);
            var second = await ReadRegistersAsync(SnapshotStart, SnapshotRegisterCount, token).ConfigureAwait(false);
            var epoch = ReadUInt64(first, 34);
            var sequence = ReadUInt64(first, 38);
            if (epoch != ReadUInt64(second, 34) || sequence != ReadUInt64(second, 38) || sequence % 2 != 0)
            {
                throw new InvalidDataException("Integrated Modbus v3 postal snapshot was torn.");
            }
            var flags = first[44];
            var exception = (flags & 2) != 0;
            return new IntegratedPostalSnapshot(
                epoch,
                sequence,
                first[42],
                first[43] == 0 ? null : new LinePostalDestination(first[43], exception),
                (flags & 1) != 0,
                exception,
                (flags & 4) != 0,
                (flags & 8) != 0,
                (flags & 16) != 0,
                (flags & 32) != 0);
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

    private async Task<T> InSessionAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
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

    private async Task InSessionAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        await InSessionAsync(async token =>
        {
            await action(token).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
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

    private async Task<ushort[]> ReadRegistersAsync(ushort address, ushort count, CancellationToken cancellationToken)
    {
        var pdu = new byte[5];
        pdu[0] = 4;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3), count);
        var response = await ExchangeAsync(pdu, cancellationToken).ConfigureAwait(false);
        if (response.Length != 2 + count * 2 || response[0] != 4 || response[1] != count * 2)
        {
            throw new InvalidDataException("Invalid integrated Modbus v3 register response.");
        }
        var registers = new ushort[count];
        for (var index = 0; index < registers.Length; index++)
        {
            registers[index] = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(2 + index * 2));
        }
        return registers;
    }

    private async Task WriteRegistersAsync(ushort address, ushort[] values, CancellationToken cancellationToken)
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
            BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(1)) != address)
        {
            throw new InvalidDataException("Invalid integrated Modbus v3 write response.");
        }
    }

    private async Task<byte[]> ExchangeAsync(byte[] pdu, CancellationToken cancellationToken)
    {
        var stream = _stream ?? throw new IOException("Integrated Modbus v3 connection is unavailable.");
        var transaction = unchecked(++_transactionId);
        var header = new byte[7];
        BinaryPrimitives.WriteUInt16BigEndian(header, transaction);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), checked((ushort)(pdu.Length + 1)));
        header[6] = 1;
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(pdu, cancellationToken).ConfigureAwait(false);
        await ReadExactlyAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (BinaryPrimitives.ReadUInt16BigEndian(header) != transaction ||
            BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2)) != 0 || header[6] != 1)
        {
            throw new InvalidDataException("Integrated Modbus v3 response header mismatch.");
        }
        var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4)) - 1;
        if (length is 0 or > 253)
        {
            throw new InvalidDataException("Integrated Modbus v3 response length is invalid.");
        }
        var response = new byte[length];
        await ReadExactlyAsync(stream, response, cancellationToken).ConfigureAwait(false);
        if ((response[0] & 0x80) != 0)
        {
            throw new InvalidDataException($"Integrated Modbus v3 exception {response[1]}.");
        }
        return response;
    }

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                throw new EndOfStreamException();
            }
            offset += count;
        }
    }

    private static void WriteUInt64(ushort[] values, int offset, ulong value)
    {
        for (var index = 0; index < 4; index++)
        {
            values[offset + index] = (ushort)((value >> (48 - index * 16)) & 0xffff);
        }
    }

    private static ulong ReadUInt64(ushort[] values, int offset)
    {
        ulong result = 0;
        for (var index = 0; index < 4; index++)
        {
            result = result << 16 | values[offset + index];
        }
        return result;
    }

    private static ulong StableHash(string value) =>
        BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private void ResetConnection()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
    }
}
