using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.Shared.Contracts;
using CustomsPostalLogistics.Xray.Contracts;
using CustomsPostalLogistics.Xray.Serial;

namespace XrayChecks;

internal static class SerialAdapterChecks
{
    internal static async Task RunAsync()
    {
        await ReadsFragmentedRs232AndRs485LifecyclesAsync();
        await RejectsCorruptFramesAsync();
        await WritesSyntheticCommandsAsync();
    }

    private static async Task ReadsFragmentedRs232AndRs485LifecyclesAsync()
    {
        foreach (var (mode, address) in new[]
        {
            (XraySerialMode.Rs232, (byte)0),
            (XraySerialMode.Rs485, (byte)17),
        })
        {
            var correlation = Guid.Parse("11111111-1111-1111-1111-111111111111").ToString("N");
            var input = SerialFixture.Join(
                SerialFixture.Frame(address, 0x81, new { }),
                SerialFixture.Frame(address, 0x82, new { correlationId = correlation, studyReference = "study-synthetic-001" }),
                SerialFixture.Frame(address, 0x83, new { correlationId = correlation }),
                SerialFixture.Frame(address, 0x84, new { correlationId = correlation, evidenceReference = "synthetic-station-evidence-001" }),
                SerialFixture.Frame(address, 0x85, new { correlationId = correlation }));
            await using var stream = new FragmentedDuplexStream(input, maxReadBytes: 1);
            await using var adapter = new XraySerialAdapter(
                stream,
                new XraySerialOptions(mode, address, 1024, TimeSpan.FromSeconds(1)),
                TimeProvider.System,
                leaveOpen: true);

            Check.True(Read(await adapter.ReadAsync(default)).Message is XrayStationReady, $"{mode} ready mapping failed");
            Check.True(Read(await adapter.ReadAsync(default)).Message is XrayAcquisitionAccepted, $"{mode} acquisition mapping failed");
            Check.True(Read(await adapter.ReadAsync(default)).Message is XrayItemDisplayed, $"{mode} display mapping failed");
            Check.True(Read(await adapter.ReadAsync(default)).Message is XrayEvidenceAvailable, $"{mode} evidence mapping failed");
            Check.True(Read(await adapter.ReadAsync(default)).Message is XrayItemCleared, $"{mode} clear mapping failed");
        }
    }

    private static async Task RejectsCorruptFramesAsync()
    {
        var input = SerialFixture.Frame(0, 0x81, new { }, corrupt: true);
        await using var stream = new FragmentedDuplexStream(input, maxReadBytes: 2);
        await using var adapter = new XraySerialAdapter(
            stream,
            new XraySerialOptions(XraySerialMode.Rs232, 0, 1024, TimeSpan.FromSeconds(1)),
            TimeProvider.System,
            leaveOpen: true);
        var invalid = Invalid(await adapter.ReadAsync(default));
        Check.True(invalid.Code == "checksum-mismatch", "corrupt serial frame had the wrong outcome");
    }

    private static async Task WritesSyntheticCommandsAsync()
    {
        await using var stream = new FragmentedDuplexStream([], maxReadBytes: 1);
        await using var adapter = new XraySerialAdapter(
            stream,
            new XraySerialOptions(XraySerialMode.Rs485, 17, 1024, TimeSpan.FromSeconds(1)),
            TimeProvider.System,
            leaveOpen: true);
        var correlation = new XrayCorrelation(
            new XrayCorrelationId(Guid.Parse("11111111-1111-1111-1111-111111111111")),
            new TransitId("transit-synthetic-xray-001"),
            7,
            null,
            null,
            new XrayStudyReference("study-synthetic-001"));
        Check.True(
            await adapter.WriteAsync(new AcquireXray(correlation), default) is XrayCommandWritten,
            "acquisition request was not written");
        Check.True(
            await adapter.WriteAsync(new ClearXray(correlation.Id), default) is XrayCommandWritten,
            "clear request was not written");
        Check.True(stream.Written.Length > 20, "serial commands produced no frames");
        Check.True(stream.Written[0] == (byte)'X' && stream.Written[3] == 17 && stream.Written[4] == 0x01, "acquisition frame header is wrong");
    }

    private static XrayMessageRead Read(ReadXrayMessageOutcome outcome) => outcome switch
    {
        XrayMessageRead read => read,
        XrayMessageReadTimedOut => throw new InvalidOperationException("unexpected x-ray read timeout"),
        XrayMessageDisconnected => throw new InvalidOperationException("unexpected x-ray disconnect"),
        XrayMessageInvalidFrame(var code) => throw new InvalidOperationException($"unexpected invalid x-ray frame:{code}"),
        null => throw new InvalidOperationException("unexpected default x-ray read outcome"),
    };

    private static XrayMessageInvalidFrame Invalid(ReadXrayMessageOutcome outcome) => outcome switch
    {
        XrayMessageInvalidFrame invalid => invalid,
        XrayMessageRead => throw new InvalidOperationException("expected invalid x-ray frame, got message"),
        XrayMessageReadTimedOut => throw new InvalidOperationException("expected invalid x-ray frame, got timeout"),
        XrayMessageDisconnected => throw new InvalidOperationException("expected invalid x-ray frame, got disconnect"),
        null => throw new InvalidOperationException("expected invalid x-ray frame, got null"),
    };
}
