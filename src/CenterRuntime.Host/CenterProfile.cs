using CustomsPostalLogistics.LineHandling.Runtime;

namespace CenterRuntime.Host;

public sealed record CenterProfile(
    string ProfileId,
    CenterEnvironment Environment,
    string ModbusHost,
    int ModbusPort,
    byte ModbusUnitId,
    TimeSpan Watchdog,
    TimeSpan OperationTimeout,
    string ListenUrl,
    string StatePath,
    string ComponentTimelinePath,
    string SimulationRunId)
{
    private const string SyntheticProfile = "synthetic-conveyor-v1";

    public static CenterProfile LoadFromEnvironment()
    {
        var environment = ParseEnvironment(Read("CPL_ENVIRONMENT", "simulation"));
        var profileId = Read("CPL_CENTER_PROFILE", SyntheticProfile);
        if (!string.Equals(profileId, SyntheticProfile, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Unknown code-defined CenterProfile {profileId}.");
        }

        if (environment == CenterEnvironment.Production)
        {
            throw new InvalidOperationException(
                "production mode rejects the synthetic profile and simulation adapter");
        }

        var artifacts = Path.GetFullPath(Read(
            "CPL_COMPONENT_ARTIFACTS",
            Path.Combine("artifacts", "center-runtime")));
        var profile = new CenterProfile(
            profileId,
            environment,
            Read("CPL_MODBUS_HOST", "127.0.0.1"),
            ParseInt("CPL_MODBUS_PORT", 1502, 1, 65535),
            checked((byte)ParseInt("CPL_MODBUS_UNIT_ID", 1, 1, 247)),
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromMilliseconds(ParseInt("CPL_OPERATION_TIMEOUT_MS", 200, 1, 499)),
            Read("CPL_LISTEN_URL", "http://127.0.0.1:18081"),
            Path.Combine(artifacts, "line-state-v1.json"),
            Path.Combine(artifacts, "timeline.ndjson"),
            Read("CPL_SIMULATION_RUN_ID", "center-runtime-development"));
        profile.Validate();
        return profile;
    }

    public void Validate()
    {
        if (Environment != CenterEnvironment.Simulation ||
            !string.Equals(ProfileId, SyntheticProfile, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Slice 1 host accepts only the reviewed simulation profile.");
        }

        if (!Uri.TryCreate(ListenUrl, UriKind.Absolute, out var listen) ||
            listen.Scheme != Uri.UriSchemeHttp)
        {
            throw new ArgumentException("CPL_LISTEN_URL must be an absolute HTTP URL.");
        }

        if (string.IsNullOrWhiteSpace(SimulationRunId))
        {
            throw new ArgumentException("CPL_SIMULATION_RUN_ID is required.");
        }

        LineControlOptions.SyntheticSlice1.Validate(Watchdog);
    }

    private static CenterEnvironment ParseEnvironment(string value) => value switch
    {
        "simulation" => CenterEnvironment.Simulation,
        "production" => CenterEnvironment.Production,
        _ => throw new ArgumentException("CPL_ENVIRONMENT must be simulation or production."),
    };

    private static int ParseInt(string name, int defaultValue, int minimum, int maximum)
    {
        var value = Read(name, defaultValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return int.TryParse(value, out var parsed) && parsed >= minimum && parsed <= maximum
            ? parsed
            : throw new ArgumentException($"{name} is outside its permitted range.");
    }

    private static string Read(string name, string defaultValue) =>
        System.Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : defaultValue;
}
