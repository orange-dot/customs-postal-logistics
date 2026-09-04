namespace CenterRuntime.Host;

public sealed record IntegratedCenterProfile(
    string PostgresConnectionString,
    string LineId,
    string OwnerInstanceId,
    string ListenUrl,
    string SimulationControlToken,
    bool AllowNonLoopbackSimulation,
    string ModbusHost,
    int ModbusPort,
    byte ModbusUnitId,
    string XrayHost,
    int XrayPort,
    string MatrixHost,
    int MatrixPort,
    Uri RegistrationBaseAddress,
    Uri CustomsBaseAddress,
    string CustomsReaderCredential,
    TimeSpan OperationTimeout,
    string ProfileIdValue,
    string PostalHost,
    int PostalPort,
    string CenterProfileId,
    string PostalTopologyDigest,
    string ModbusContractDigest)
{
    public const string ProfileId = "synthetic-integrated-line-v2";
    public const string PostalProfileId = "synthetic-integrated-postal-line-v3";

    public bool PostalSortingEnabled => ProfileIdValue == PostalProfileId;

    public static IntegratedCenterProfile LoadFromEnvironment()
    {
        if (Read("CPL_ENVIRONMENT", "simulation") != "simulation")
        {
            throw new InvalidOperationException("The integrated synthetic profile is simulation-only.");
        }
        if (Read("CPL_XRAY_PROTOCOL_VERSION", "2") != "2")
        {
            throw new InvalidOperationException("Slice 4 requires X-ray serial v2 and forbids runtime downgrade.");
        }
        var postgres = Environment.GetEnvironmentVariable("CENTER_RUNTIME_POSTGRES");
        if (string.IsNullOrWhiteSpace(postgres))
        {
            throw new InvalidOperationException("CENTER_RUNTIME_POSTGRES is required; no runtime fallback exists.");
        }

        var selectedProfile = Read("CPL_CENTER_PROFILE", ProfileId);
        if (selectedProfile is not (ProfileId or PostalProfileId))
        {
            throw new InvalidOperationException("Integrated Center Runtime requires a reviewed v2 or v3 profile.");
        }
        var profile = new IntegratedCenterProfile(
            postgres,
            Read("CPL_LINE_ID", "synthetic-line-1"),
            Read("CPL_OWNER_INSTANCE_ID", $"center-{Environment.ProcessId}"),
            Read("CPL_LISTEN_URL", "http://127.0.0.1:18081"),
            ReadRequired("CPL_SIMULATION_CONTROL_TOKEN"),
            ParseBoolean("CPL_ALLOW_NON_LOOPBACK_SIMULATION", false),
            Read("CPL_MODBUS_HOST", "127.0.0.1"),
            ParsePort("CPL_MODBUS_PORT", 1502),
            checked((byte)ParseInt("CPL_MODBUS_UNIT_ID", 1, 1, 247)),
            Read("CPL_XRAY_HOST", "127.0.0.1"),
            ParsePort("CPL_XRAY_PORT", 16002),
            Read("CPL_MATRIX_HOST", "127.0.0.1"),
            ParsePort("CPL_MATRIX_PORT", 17001),
            ParseHttpUri("CPL_REGISTRATION_URL", "http://127.0.0.1:18083"),
            ParseHttpUri("CPL_CUSTOMS_URL", "http://127.0.0.1:18084"),
            ReadRequired("CPL_CUSTOMS_READER_CREDENTIAL"),
            TimeSpan.FromMilliseconds(ParseInt("CPL_OPERATION_TIMEOUT_MS", 500, 50, 10_000)),
            selectedProfile,
            Read("CPL_POSTAL_HOST", "127.0.0.1"),
            ParsePort("CPL_POSTAL_PORT", 19090),
            Read("CPL_POSTAL_CENTER_PROFILE", "synthetic-center-v3"),
            Read("CPL_POSTAL_TOPOLOGY_DIGEST", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"),
            Read("CPL_MODBUS_CONTRACT_DIGEST", "2e19198441f00429d2d09ad5f1af9cc3b62d8c713ec9699a99f9140efab40dfd"));
        profile.Validate();
        return profile;
    }

    private void Validate()
    {
        if (string.IsNullOrWhiteSpace(LineId) || string.IsNullOrWhiteSpace(OwnerInstanceId) ||
            string.IsNullOrWhiteSpace(ModbusHost) || string.IsNullOrWhiteSpace(XrayHost) ||
            string.IsNullOrWhiteSpace(MatrixHost) || string.IsNullOrWhiteSpace(PostalHost) ||
            string.IsNullOrWhiteSpace(CenterProfileId) || PostalTopologyDigest.Length != 64 ||
            ModbusContractDigest.Length != 64)
        {
            throw new ArgumentException("Integrated profile identities and hosts are required.");
        }
        SimulationControlAccess.ValidateConfiguration(
            ListenUrl,
            SimulationControlToken,
            AllowNonLoopbackSimulation);
    }

    private static Uri ParseHttpUri(string name, string defaultValue)
    {
        var value = Read(name, defaultValue);
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp
            ? uri
            : throw new ArgumentException($"{name} must be an absolute HTTP URL.");
    }

    private static int ParsePort(string name, int defaultValue) => ParseInt(name, defaultValue, 1, 65_535);

    private static int ParseInt(string name, int defaultValue, int minimum, int maximum)
    {
        var value = Read(name, defaultValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return int.TryParse(value, out var parsed) && parsed >= minimum && parsed <= maximum
            ? parsed
            : throw new ArgumentException($"{name} is outside its permitted range.");
    }

    private static bool ParseBoolean(string name, bool defaultValue)
    {
        var value = Read(name, defaultValue.ToString());
        return bool.TryParse(value, out var parsed)
            ? parsed
            : throw new ArgumentException($"{name} must be true or false.");
    }

    private static string ReadRequired(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"{name} is required.");

    private static string Read(string name, string defaultValue) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : defaultValue;
}
