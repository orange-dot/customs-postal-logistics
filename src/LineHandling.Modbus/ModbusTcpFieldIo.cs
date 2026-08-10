using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.LineHandling.Runtime;

namespace CustomsPostalLogistics.LineHandling.Modbus;

public sealed class ModbusTcpFieldIo : IConveyorFieldIo, IAsyncDisposable
{
    private readonly ModbusTcpOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TcpClient? _client;
    private NetworkStream? _stream;
    private ushort _transactionId;
    private long _observationSequence;

    public ModbusTcpFieldIo(ModbusTcpOptions options, TimeProvider timeProvider)
    {
        options.Validate();
        _options = options;
        _timeProvider = timeProvider;
    }

    public async Task<ReadFieldStateOutcome> ReadStateAsync(
        CorrelationId correlationId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await ExecuteAsync(async token =>
            {
                var coils = DecodeBits(await ExchangeAsync(1, 0, 2, token).ConfigureAwait(false), 1, 2);
                var discrete = DecodeBits(await ExchangeAsync(2, 0, 7, token).ConfigureAwait(false), 2, 7);
                var registers = DecodeRegisters(await ExchangeAsync(4, 0, 3, token).ConfigureAwait(false), 4, 3);
                var quality = registers[0] switch
                {
                    1 => ObservationQuality.Fresh,
                    2 => ObservationQuality.Stale,
                    3 => ObservationQuality.Unknown,
                    4 => ObservationQuality.Invalid,
                    _ => ObservationQuality.Invalid,
                };
                var observedAt = _timeProvider.GetUtcNow();
                var sequence = Interlocked.Increment(ref _observationSequence);
                var observations = ImmutableArray.Create(
                    Observation(ConveyorSignals.MotorRunRequest, coils[0], quality, sequence, observedAt),
                    Observation(ConveyorSignals.DiverterExceptionRequest, coils[1], quality, sequence, observedAt),
                    Observation(ConveyorSignals.EntrySensor, discrete[0], quality, sequence, observedAt),
                    Observation(ConveyorSignals.TrackingSensor, discrete[1], quality, sequence, observedAt),
                    Observation(ConveyorSignals.ExitSensor, discrete[2], quality, sequence, observedAt),
                    Observation(ConveyorSignals.MotorRunningFeedback, discrete[3], quality, sequence, observedAt),
                    Observation(ConveyorSignals.DiverterExceptionFeedback, discrete[4], quality, sequence, observedAt),
                    Observation(ConveyorSignals.EmergencyStopActive, discrete[5], quality, sequence, observedAt),
                    Observation(ConveyorSignals.JamActive, discrete[6], quality, sequence, observedAt));
                return (ReadFieldStateOutcome)new FieldStateRead(new FieldStateSnapshot(
                    observations,
                    registers[1],
                    registers[2],
                    observedAt));
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new FieldStateTimedOut(_options.OperationTimeout);
        }
        catch (ModbusProtocolException error)
        {
            return new FieldStateInvalidResponse(error.Code);
        }
        catch (IOException)
        {
            return new FieldStateDisconnected();
        }
        catch (SocketException)
        {
            return new FieldStateDisconnected();
        }
    }

    public async Task<FieldWriteOutcome> WriteAsync(
        FieldCommand command,
        CancellationToken cancellationToken)
    {
        var request = EncodeWrite(command);
        if (request is null)
        {
            return new FieldWriteInvalidResponse("unsupported-command");
        }

        try
        {
            return await ExecuteAsync(async token =>
            {
                var response = await ExchangeAsync(
                    request.Value.Function,
                    request.Value.Address,
                    request.Value.Value,
                    token).ConfigureAwait(false);
                ValidateWriteEcho(response, request.Value.Function, request.Value.Address, request.Value.Value);
                return (FieldWriteOutcome)new FieldWriteAccepted();
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new FieldWriteTimedOut(_options.OperationTimeout);
        }
        catch (ModbusProtocolException error) when (error.IsDeviceException)
        {
            return new FieldWriteRejected(error.Code);
        }
        catch (ModbusProtocolException error)
        {
            return new FieldWriteInvalidResponse(error.Code);
        }
        catch (IOException)
        {
            return new FieldWriteDisconnected();
        }
        catch (SocketException)
        {
            return new FieldWriteDisconnected();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ResetConnection();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(_options.OperationTimeout, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await EnsureConnectedAsync(linked.Token).ConfigureAwait(false);
            return await operation(linked.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (RequiresConnectionReset(error))
        {
            ResetConnection();
            throw;
        }
        finally
        {
            _gate.Release();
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

    private async Task<byte[]> ExchangeAsync(
        byte function,
        ushort address,
        ushort value,
        CancellationToken cancellationToken)
    {
        var stream = _stream ?? throw new IOException("Modbus stream is unavailable.");
        var transactionId = unchecked(++_transactionId);
        Span<byte> request = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(request, transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(request[2..], 0);
        BinaryPrimitives.WriteUInt16BigEndian(request[4..], 6);
        request[6] = _options.UnitId;
        request[7] = function;
        BinaryPrimitives.WriteUInt16BigEndian(request[8..], address);
        BinaryPrimitives.WriteUInt16BigEndian(request[10..], value);
        await stream.WriteAsync(request.ToArray(), cancellationToken).ConfigureAwait(false);

        var header = new byte[7];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (BinaryPrimitives.ReadUInt16BigEndian(header) != transactionId)
        {
            throw new ModbusProtocolException("transaction-id-mismatch");
        }

        if (BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2)) != 0)
        {
            throw new ModbusProtocolException("protocol-id-mismatch");
        }

        if (header[6] != _options.UnitId)
        {
            throw new ModbusProtocolException("unit-id-mismatch");
        }

        var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
        if (length is < 2 or > 254)
        {
            throw new ModbusProtocolException("invalid-length");
        }

        var response = new byte[length - 1];
        await stream.ReadExactlyAsync(response, cancellationToken).ConfigureAwait(false);
        if (response[0] == (byte)(function | 0x80))
        {
            if (response.Length != 2)
            {
                throw new ModbusProtocolException("malformed-exception");
            }

            throw new ModbusProtocolException($"modbus-exception-{response[1]:X2}", isDeviceException: true);
        }

        if (response[0] != function)
        {
            throw new ModbusProtocolException("function-mismatch");
        }

        return response;
    }

    private static bool[] DecodeBits(byte[] response, byte function, int count)
    {
        if (response.Length < 3 || response[0] != function || response[1] != response.Length - 2)
        {
            throw new ModbusProtocolException("invalid-bit-response");
        }

        var values = new bool[count];
        for (var index = 0; index < count; index++)
        {
            var byteIndex = 2 + index / 8;
            if (byteIndex >= response.Length)
            {
                throw new ModbusProtocolException("truncated-bit-response");
            }

            values[index] = (response[byteIndex] & (1 << (index % 8))) != 0;
        }

        return values;
    }

    private static ushort[] DecodeRegisters(byte[] response, byte function, int count)
    {
        if (response.Length != 2 + count * 2 || response[0] != function || response[1] != count * 2)
        {
            throw new ModbusProtocolException("invalid-register-response");
        }

        var values = new ushort[count];
        for (var index = 0; index < count; index++)
        {
            values[index] = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(2 + index * 2));
        }

        return values;
    }

    private static void ValidateWriteEcho(byte[] response, byte function, ushort address, ushort value)
    {
        if (response.Length != 5 || response[0] != function ||
            BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(1)) != address ||
            BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(3)) != value)
        {
            throw new ModbusProtocolException("invalid-write-echo");
        }
    }

    private static FieldObservation Observation(
        SignalId signal,
        bool value,
        ObservationQuality quality,
        long sequence,
        DateTimeOffset observedAt) => new(
            signal,
            new BooleanFieldValue(value),
            quality,
            ConnectionState.Connected,
            sequence,
            observedAt);

    private static WriteRequest? EncodeWrite(FieldCommand command)
    {
        if (command.Signal == ConveyorSignals.MotorRunRequest ||
            command.Signal == ConveyorSignals.DiverterExceptionRequest)
        {
            var address = command.Signal == ConveyorSignals.MotorRunRequest ? (ushort)0 : (ushort)1;
            return command.RequestedValue switch
            {
                BooleanFieldValue(true) => new WriteRequest(5, address, 0xff00),
                BooleanFieldValue(false) => new WriteRequest(5, address, 0x0000),
                RegisterFieldValue => null,
                null => null,
            };
        }

        if (command.Signal == ConveyorSignals.WatchdogHeartbeat)
        {
            return command.RequestedValue switch
            {
                RegisterFieldValue(var value) => new WriteRequest(6, 0, value),
                BooleanFieldValue => null,
                null => null,
            };
        }

        return null;
    }

    private void ResetConnection()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
    }

    private static bool RequiresConnectionReset(Exception error) => error switch
    {
        OperationCanceledException => true,
        IOException => true,
        SocketException => true,
        ModbusProtocolException { IsDeviceException: false } => true,
        ModbusProtocolException => false,
        _ => false,
    };

    private readonly record struct WriteRequest(byte Function, ushort Address, ushort Value);

    private sealed class ModbusProtocolException(string code, bool isDeviceException = false) : Exception(code)
    {
        public string Code { get; } = code;

        public bool IsDeviceException { get; } = isDeviceException;
    }
}
