using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.LineHandling.Modbus;
using CustomsPostalLogistics.LineHandling.Runtime;

namespace LineHandlingChecks;

internal static class ModbusAdapterChecks
{
    public static async Task RunAsync()
    {
        await NormalReadAndWriteAsync();
        await RejectedWriteIsTypedAsync();
        await MalformedResponseIsTypedAsync();
        await DisconnectIsTypedAsync();
        await TimeoutIsTypedAsync();
        await CallerCancellationIsPreservedAsync();
    }

    private static async Task NormalReadAndWriteAsync()
    {
        await using var server = new ModbusFixtureServer(FixtureBehavior.Normal);
        await using var adapter = Adapter(server.Port, TimeSpan.FromSeconds(1));
        var read = await adapter.ReadStateAsync(new CorrelationId("normal-read"), CancellationToken.None);
        var snapshot = Check.Read(read, "normal Modbus reads must return typed state");
        Check.True(
            snapshot.ConnectionEpoch == 1 && snapshot.RestartCount == 0 &&
            snapshot.Observations.All(observation => observation.Quality == ObservationQuality.Fresh),
            "normal snapshot must retain quality and lifecycle registers");
        var write = await adapter.WriteAsync(
            new FieldCommand(
                ConveyorSignals.MotorRunRequest,
                new BooleanFieldValue(true),
                1,
                new CorrelationId("normal-write"),
                DateTimeOffset.UtcNow),
            CancellationToken.None);
        Check.Accepted(write, "valid Modbus write echo must be accepted");
    }

    private static async Task RejectedWriteIsTypedAsync()
    {
        await using var server = new ModbusFixtureServer(FixtureBehavior.RejectWrite);
        await using var adapter = Adapter(server.Port, TimeSpan.FromSeconds(1));
        var outcome = await adapter.WriteAsync(
            new FieldCommand(
                ConveyorSignals.MotorRunRequest,
                new BooleanFieldValue(true),
                1,
                new CorrelationId("rejected-write"),
                DateTimeOffset.UtcNow),
            CancellationToken.None);
        Check.Rejected(outcome, "Modbus device exception must be a rejected write");
    }

    private static async Task MalformedResponseIsTypedAsync()
    {
        await using var server = new ModbusFixtureServer(FixtureBehavior.WrongTransaction);
        await using var adapter = Adapter(server.Port, TimeSpan.FromSeconds(1));
        var outcome = await adapter.ReadStateAsync(new CorrelationId("malformed"), CancellationToken.None);
        Check.ReadInvalid(outcome, "wrong transaction ID must be invalid response");
    }

    private static async Task DisconnectIsTypedAsync()
    {
        await using var server = new ModbusFixtureServer(FixtureBehavior.Disconnect);
        await using var adapter = Adapter(server.Port, TimeSpan.FromSeconds(1));
        var outcome = await adapter.ReadStateAsync(new CorrelationId("disconnect"), CancellationToken.None);
        Check.ReadDisconnected(outcome, "EOF must be a disconnected outcome");
    }

    private static async Task TimeoutIsTypedAsync()
    {
        await using var server = new ModbusFixtureServer(FixtureBehavior.Hang);
        await using var adapter = Adapter(server.Port, TimeSpan.FromMilliseconds(50));
        var outcome = await adapter.ReadStateAsync(new CorrelationId("timeout"), CancellationToken.None);
        Check.ReadTimedOut(outcome, "adapter time budget must return typed timeout");
    }

    private static async Task CallerCancellationIsPreservedAsync()
    {
        await using var server = new ModbusFixtureServer(FixtureBehavior.Hang);
        await using var adapter = Adapter(server.Port, TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        try
        {
            await adapter.ReadStateAsync(new CorrelationId("cancelled"), cancellation.Token);
            throw new InvalidOperationException("caller cancellation was converted to an adapter outcome");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
    }

    private static ModbusTcpFieldIo Adapter(int port, TimeSpan timeout) => new(
        new ModbusTcpOptions("127.0.0.1", port, 1, timeout),
        TimeProvider.System);
}

internal enum FixtureBehavior
{
    Normal,
    RejectWrite,
    WrongTransaction,
    Disconnect,
    Hang,
}

internal sealed class ModbusFixtureServer : IAsyncDisposable
{
    private readonly FixtureBehavior _behavior;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _serve;

    public ModbusFixtureServer(FixtureBehavior behavior)
    {
        _behavior = behavior;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _serve = ServeAsync(_stopping.Token);
    }

    public int Port { get; }

    public async ValueTask DisposeAsync()
    {
        _stopping.Cancel();
        _listener.Stop();
        try
        {
            await _serve.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
        }
        catch (SocketException) when (_stopping.IsCancellationRequested)
        {
        }
        finally
        {
            _stopping.Dispose();
        }
    }

    private async Task ServeAsync(CancellationToken cancellationToken)
    {
        using var client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
        if (_behavior == FixtureBehavior.Disconnect)
        {
            return;
        }

        await using var stream = client.GetStream();
        while (!cancellationToken.IsCancellationRequested)
        {
            var header = new byte[7];
            try
            {
                await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
            }
            catch (EndOfStreamException)
            {
                return;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
            var request = new byte[length - 1];
            await stream.ReadExactlyAsync(request, cancellationToken).ConfigureAwait(false);
            if (_behavior == FixtureBehavior.Hang)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            }

            var response = Response(request);
            if (_behavior == FixtureBehavior.WrongTransaction)
            {
                BinaryPrimitives.WriteUInt16BigEndian(
                    header,
                    unchecked((ushort)(BinaryPrimitives.ReadUInt16BigEndian(header) + 1)));
            }

            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), 0);
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), (ushort)(response.Length + 1));
            await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(response, cancellationToken).ConfigureAwait(false);
        }
    }

    private byte[] Response(byte[] request)
    {
        var function = request[0];
        if (_behavior == FixtureBehavior.RejectWrite && function is 5 or 6)
        {
            return [unchecked((byte)(function | 0x80)), 4];
        }

        return function switch
        {
            1 => [1, 1, 0],
            2 => [2, 1, 0],
            4 => [4, 6, 0, 1, 0, 1, 0, 0],
            5 or 6 => request,
            _ => [unchecked((byte)(function | 0x80)), 1],
        };
    }
}
