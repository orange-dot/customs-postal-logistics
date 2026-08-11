using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using CustomsPostalLogistics.Xray.Contracts;
using CustomsPostalLogistics.Xray.MatrixTcp;

namespace XrayChecks;

internal static class MatrixAdapterChecks
{
    internal static async Task RunAsync()
    {
        await ReassemblesFragmentedDecisionStreamAsync();
        await KeepsEvidenceRoleSeparateAsync();
        await RejectsUnboundedFramesAsync();
    }

    private static async Task ReassemblesFragmentedDecisionStreamAsync()
    {
        var correlation = "11111111111111111111111111111111";
        var frames = new[]
        {
            MatrixFixture.Frame(new
            {
                version = "matrix-synthetic-v1", kind = "decision", role = "decisions",
                messageId = "matrix-synthetic-decision-001", correlationId = correlation,
                sourceTime = "2026-08-11T10:00:00Z",
                body = new { decision = "advisory_positive", studyReference = "study-synthetic-001" },
            }),
            MatrixFixture.Frame(new
            {
                version = "matrix-synthetic-v1", kind = "decision", role = "decisions",
                messageId = "matrix-synthetic-decision-002", correlationId = correlation,
                sourceTime = "2026-08-11T10:00:01Z",
                body = new { decision = "restrictive", studyReference = "study-synthetic-001" },
            }),
        };
        await WithServerAsync(async (port, serverTask) =>
        {
            await using var client = new MatrixTcpClient(
                new MatrixTcpOptions("127.0.0.1", port, MatrixSubscriptionRole.Decisions, 4096, TimeSpan.FromSeconds(2)),
                TimeProvider.System);
            await client.ConnectAndSubscribeAsync(
                new MatrixMessageId("subscription-synthetic-decisions"),
                new DateTimeOffset(2026, 8, 11, 9, 59, 59, TimeSpan.Zero),
                default);
            var first = Decision(Read(await client.ReadAsync(default)).Message);
            var second = Decision(Read(await client.ReadAsync(default)).Message);
            Check.True(first.Decision == MatrixDecisionCode.AdvisoryPositive, "first decision code changed");
            Check.True(second.Decision == MatrixDecisionCode.Restrictive, "later restrictive decision did not stream separately");
            await serverTask;
        }, "decisions", frames, singleByteWrites: true);
    }

    private static async Task KeepsEvidenceRoleSeparateAsync()
    {
        var frame = MatrixFixture.Frame(new
        {
            version = "matrix-synthetic-v1", kind = "evidence-reference", role = "evidence",
            messageId = "matrix-synthetic-evidence-001", correlationId = "11111111111111111111111111111111",
            sourceTime = "2026-08-11T10:00:00Z",
            body = new { reference = "synthetic-matrix-evidence-001", studyReference = "study-synthetic-001" },
        });
        await WithServerAsync(async (port, serverTask) =>
        {
            await using var client = new MatrixTcpClient(
                new MatrixTcpOptions("127.0.0.1", port, MatrixSubscriptionRole.Evidence, 4096, TimeSpan.FromSeconds(2)),
                TimeProvider.System);
            await client.ConnectAndSubscribeAsync(
                new MatrixMessageId("subscription-synthetic-evidence"),
                new DateTimeOffset(2026, 8, 11, 9, 59, 59, TimeSpan.Zero),
                default);
            var evidence = Evidence(Read(await client.ReadAsync(default)).Message);
            Check.True(evidence.EvidenceReference.Value == "synthetic-matrix-evidence-001", "evidence reference changed");
            await serverTask;
        }, "evidence", [frame], singleByteWrites: false);
    }

    private static async Task RejectsUnboundedFramesAsync()
    {
        var prefix = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(prefix, 4097);
        await WithServerAsync(async (port, serverTask) =>
        {
            await using var client = new MatrixTcpClient(
                new MatrixTcpOptions("127.0.0.1", port, MatrixSubscriptionRole.Decisions, 4096, TimeSpan.FromSeconds(2)),
                TimeProvider.System);
            await client.ConnectAndSubscribeAsync(
                new MatrixMessageId("subscription-synthetic-unbounded"),
                new DateTimeOffset(2026, 8, 11, 9, 59, 59, TimeSpan.Zero),
                default);
            var invalid = Invalid(await client.ReadAsync(default));
            Check.True(invalid.Code == "invalid-frame-length", "unbounded Matrix frame had the wrong outcome");
            await serverTask;
        }, "decisions", [prefix], singleByteWrites: false);
    }

    private static async Task WithServerAsync(
        Func<int, Task, Task> clientAction,
        string expectedRole,
        IReadOnlyList<byte[]> frames,
        bool singleByteWrites)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var serverTask = Task.Run(async () =>
            {
                using var connection = await listener.AcceptTcpClientAsync();
                await using var stream = connection.GetStream();
                using var subscription = await MatrixFixture.ReadAsync(stream, default);
                var role = subscription.RootElement.GetProperty("role").GetString();
                Check.True(role == expectedRole, $"Matrix subscription role changed: {role}");
                foreach (var frame in frames)
                {
                    if (singleByteWrites)
                    {
                        foreach (var value in frame)
                        {
                            await stream.WriteAsync(new byte[] { value });
                        }
                    }
                    else
                    {
                        await stream.WriteAsync(frame);
                    }
                }
            });
            await clientAction(port, serverTask);
        }
        finally
        {
            listener.Stop();
        }
    }

    private static MatrixMessageRead Read(ReadMatrixMessageOutcome outcome) => outcome switch
    {
        MatrixMessageRead read => read,
        MatrixMessageReadTimedOut => throw new InvalidOperationException("unexpected Matrix timeout"),
        MatrixMessageDisconnected => throw new InvalidOperationException("unexpected Matrix disconnect"),
        MatrixMessageInvalidFrame(var code) => throw new InvalidOperationException($"unexpected invalid Matrix frame:{code}"),
        MatrixMessageUnsupportedKind(var kind) => throw new InvalidOperationException($"unexpected Matrix kind:{kind}"),
        null => throw new InvalidOperationException("unexpected default Matrix read outcome"),
    };

    private static MatrixDecisionReceived Decision(MatrixMessage message) => message switch
    {
        MatrixDecisionReceived decision => decision,
        MatrixEvidenceReceived => throw new InvalidOperationException("expected Matrix decision, got evidence"),
        null => throw new InvalidOperationException("expected Matrix decision, got null"),
    };

    private static MatrixEvidenceReceived Evidence(MatrixMessage message) => message switch
    {
        MatrixEvidenceReceived evidence => evidence,
        MatrixDecisionReceived => throw new InvalidOperationException("expected Matrix evidence, got decision"),
        null => throw new InvalidOperationException("expected Matrix evidence, got null"),
    };

    private static MatrixMessageInvalidFrame Invalid(ReadMatrixMessageOutcome outcome) => outcome switch
    {
        MatrixMessageInvalidFrame invalid => invalid,
        MatrixMessageRead => throw new InvalidOperationException("expected invalid Matrix frame, got message"),
        MatrixMessageReadTimedOut => throw new InvalidOperationException("expected invalid Matrix frame, got timeout"),
        MatrixMessageDisconnected => throw new InvalidOperationException("expected invalid Matrix frame, got disconnect"),
        MatrixMessageUnsupportedKind => throw new InvalidOperationException("expected invalid Matrix frame, got unsupported kind"),
        null => throw new InvalidOperationException("expected invalid Matrix frame, got null"),
    };
}
