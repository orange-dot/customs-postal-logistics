using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace CenterRuntime.Postgres;

public union AcquireLineLeaseOutcome(LineLeaseAcquired, LineLeaseUnavailable);

public sealed record LineLeaseAcquired(LineLease Lease);

public sealed record LineLeaseUnavailable;

public sealed class LineLease : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _heartbeatInterval;
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _monitor;
    private volatile bool _isHeld;

    private LineLease(
        NpgsqlConnection connection,
        string lineId,
        string ownerInstanceId,
        long epoch,
        TimeProvider timeProvider,
        TimeSpan heartbeatInterval)
    {
        _connection = connection;
        LineId = lineId;
        OwnerInstanceId = ownerInstanceId;
        Epoch = epoch;
        _timeProvider = timeProvider;
        _heartbeatInterval = heartbeatInterval;
        _isHeld = true;
    }

    public string LineId { get; }

    public string OwnerInstanceId { get; }

    public long Epoch { get; }

    public bool IsHeld => _isHeld;

    public CancellationToken LeaseLost => _lifetime.Token;

    public Exception? Failure { get; private set; }

    public static async Task<AcquireLineLeaseOutcome> AcquireAsync(
        string connectionString,
        string lineId,
        string ownerInstanceId,
        TimeProvider timeProvider,
        TimeSpan heartbeatInterval,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(lineId) || string.IsNullOrWhiteSpace(ownerInstanceId))
        {
            throw new ArgumentException("Line and owner instance identities are required.");
        }
        if (heartbeatInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(heartbeatInterval));
        }

        var leaseConnectionString = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
        }.ConnectionString;
        var connection = new NpgsqlConnection(leaseConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection))
            {
                command.Parameters.AddWithValue("key", AdvisoryKey(lineId));
                var acquired = (bool?)await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) == true;
                if (!acquired)
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                    return new LineLeaseUnavailable();
                }
            }

            long epoch;
            await using (var command = new NpgsqlCommand("""
                INSERT INTO line_owners (line_id, owner_epoch, owner_instance_id, heartbeat_at)
                VALUES (@line_id, 1, @owner_instance_id, @heartbeat_at)
                ON CONFLICT (line_id) DO UPDATE
                SET owner_epoch = line_owners.owner_epoch + 1,
                    owner_instance_id = EXCLUDED.owner_instance_id,
                    heartbeat_at = EXCLUDED.heartbeat_at
                RETURNING owner_epoch
                """, connection))
            {
                command.Parameters.AddWithValue("line_id", lineId);
                command.Parameters.AddWithValue("owner_instance_id", ownerInstanceId);
                command.Parameters.AddWithValue("heartbeat_at", timeProvider.GetUtcNow());
                epoch = (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Line owner epoch was not returned."));
            }

            var lease = new LineLease(connection, lineId, ownerInstanceId, epoch, timeProvider, heartbeatInterval);
            lease._monitor = lease.MonitorAsync();
            return new LineLeaseAcquired(lease);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _isHeld = false;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        await _connection.DisposeAsync().ConfigureAwait(false);
        if (_monitor is not null)
        {
            await _monitor.ConfigureAwait(false);
        }
        _lifetime.Dispose();
    }

    private async Task MonitorAsync()
    {
        using var timer = new PeriodicTimer(_heartbeatInterval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token).ConfigureAwait(false))
            {
                await using var command = new NpgsqlCommand("""
                    UPDATE line_owners
                    SET heartbeat_at = @heartbeat_at
                    WHERE line_id = @line_id
                      AND owner_epoch = @owner_epoch
                      AND owner_instance_id = @owner_instance_id
                    """, _connection);
                command.Parameters.AddWithValue("heartbeat_at", _timeProvider.GetUtcNow());
                command.Parameters.AddWithValue("line_id", LineId);
                command.Parameters.AddWithValue("owner_epoch", Epoch);
                command.Parameters.AddWithValue("owner_instance_id", OwnerInstanceId);
                if (await command.ExecuteNonQueryAsync(_lifetime.Token).ConfigureAwait(false) != 1)
                {
                    throw new InvalidOperationException("Persistent line ownership no longer matches the active lease.");
                }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (error is NpgsqlException or IOException or InvalidOperationException)
        {
            Failure = error;
            _isHeld = false;
            await _lifetime.CancelAsync().ConfigureAwait(false);
        }
    }

    private static long AdvisoryKey(string lineId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(lineId));
        return BinaryPrimitives.ReadInt64BigEndian(hash);
    }
}
