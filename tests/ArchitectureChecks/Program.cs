using System.Text.RegularExpressions;
using System.Xml.Linq;

var root = FindRepositoryRoot(Environment.CurrentDirectory);
var errors = new List<string>();

foreach (var project in Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories))
{
    var relativeProject = Path.GetRelativePath(root, project);
    if (relativeProject.StartsWith($"simulator{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
    {
        errors.Add($"simulator must not contain a product project: {relativeProject}");
        continue;
    }

    var document = XDocument.Load(project);
    foreach (var reference in document.Descendants("ProjectReference"))
    {
        var include = reference.Attribute("Include")?.Value ?? string.Empty;
        if (include.Contains("simulator", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"product project references simulator: {relativeProject} -> {include}");
        }
    }
}

RequireReferences(
    root,
    "src/Shared.Contracts/Shared.Contracts.csproj",
    [],
    errors);
RequireReferences(
    root,
    "src/LineHandling.Contracts/LineHandling.Contracts.csproj",
    ["../Shared.Contracts/Shared.Contracts.csproj"],
    errors);
RequireReferences(
    root,
    "src/LineHandling.Runtime/LineHandling.Runtime.csproj",
    ["../LineHandling.Contracts/LineHandling.Contracts.csproj"],
    errors);
RequireReferences(
    root,
    "src/LineHandling.Modbus/LineHandling.Modbus.csproj",
    [
        "../LineHandling.Contracts/LineHandling.Contracts.csproj",
        "../LineHandling.Runtime/LineHandling.Runtime.csproj",
    ],
    errors);
RequireReferences(
    root,
    "src/Xray.Contracts/Xray.Contracts.csproj",
    [
        "../LineHandling.Contracts/LineHandling.Contracts.csproj",
        "../Shared.Contracts/Shared.Contracts.csproj",
    ],
    errors);
RequireReferences(
    root,
    "src/Xray.Runtime/Xray.Runtime.csproj",
    ["../Xray.Contracts/Xray.Contracts.csproj"],
    errors);
RequireReferences(
    root,
    "src/Xray.Serial/Xray.Serial.csproj",
    [
        "../Xray.Contracts/Xray.Contracts.csproj",
        "../Xray.Runtime/Xray.Runtime.csproj",
    ],
    errors);
RequireReferences(
    root,
    "src/Xray.MatrixTcp/Xray.MatrixTcp.csproj",
    [
        "../Xray.Contracts/Xray.Contracts.csproj",
        "../Xray.Runtime/Xray.Runtime.csproj",
    ],
    errors);
RequireReferences(
    root,
    "src/PostalSorting.Contracts/PostalSorting.Contracts.csproj",
    ["../Shared.Contracts/Shared.Contracts.csproj"],
    errors);
RequireReferences(
    root,
    "src/PostalSorting.Runtime/PostalSorting.Runtime.csproj",
    [
        "../PostalSorting.Contracts/PostalSorting.Contracts.csproj",
        "../Shared.Contracts/Shared.Contracts.csproj",
    ],
    errors);
RequireReferences(
    root,
    "src/PostalSorting.Tcp/PostalSorting.Tcp.csproj",
    [
        "../PostalSorting.Contracts/PostalSorting.Contracts.csproj",
        "../PostalSorting.Runtime/PostalSorting.Runtime.csproj",
    ],
    errors);
RequireReferences(
    root,
    "src/CenterRuntime.Postgres/CenterRuntime.Postgres.csproj",
    [
        "../LineHandling.Runtime/LineHandling.Runtime.csproj",
        "../PostalSorting.Contracts/PostalSorting.Contracts.csproj",
        "../PostalSorting.Runtime/PostalSorting.Runtime.csproj",
        "../Shared.Contracts/Shared.Contracts.csproj",
        "../Xray.Runtime/Xray.Runtime.csproj",
    ],
    errors);
RequireReferences(
    root,
    "src/CenterRuntime.DatabaseMigrator/CenterRuntime.DatabaseMigrator.csproj",
    [
        "../CenterRuntime.Postgres/CenterRuntime.Postgres.csproj",
        "../PostalSorting.Contracts/PostalSorting.Contracts.csproj",
        "../PostalSorting.Runtime/PostalSorting.Runtime.csproj",
    ],
    errors);
RequireReferences(
    root,
    "src/CenterRuntime.Host/CenterRuntime.Host.csproj",
    [
        "../CenterRuntime.Postgres/CenterRuntime.Postgres.csproj",
        "../LineHandling.Contracts/LineHandling.Contracts.csproj",
        "../LineHandling.Modbus/LineHandling.Modbus.csproj",
        "../LineHandling.Runtime/LineHandling.Runtime.csproj",
        "../PostalSorting.Contracts/PostalSorting.Contracts.csproj",
        "../PostalSorting.Runtime/PostalSorting.Runtime.csproj",
        "../PostalSorting.Tcp/PostalSorting.Tcp.csproj",
        "../Xray.Contracts/Xray.Contracts.csproj",
        "../Xray.MatrixTcp/Xray.MatrixTcp.csproj",
        "../Xray.Runtime/Xray.Runtime.csproj",
        "../Xray.Serial/Xray.Serial.csproj",
    ],
    errors);

var publicType = new Regex(@"^public\s+(?:(?:sealed|readonly|abstract)\s+)*(?:class|record|struct|enum|interface|union)\b", RegexOptions.Multiline);
foreach (var contractProject in new[] { "LineHandling.Contracts", "Xray.Contracts", "PostalSorting.Contracts" })
{
    var contracts = Path.Combine(root, "src", contractProject);
    foreach (var source in Directory.EnumerateFiles(contracts, "*.cs"))
    {
        var count = publicType.Matches(File.ReadAllText(source)).Count;
        if (count != 1)
        {
            errors.Add($"contract file must declare exactly one public type: {contractProject}/{Path.GetFileName(source)} ({count})");
        }
    }
}

var sharedContracts = Path.Combine(root, "src", "Shared.Contracts");
var sharedPublicTypes = Directory.EnumerateFiles(sharedContracts, "*.cs")
    .SelectMany(source => publicType.Matches(File.ReadAllText(source))
        .Select(match => (File: Path.GetFileName(source), Declaration: match.Value)))
    .ToArray();
var expectedSharedFiles = new[]
{
    "HandlingCaseId.cs",
    "PostalItemIdentifier.cs",
    "TransitId.cs",
};
var actualSharedFiles = sharedPublicTypes.Select(type => type.File).Order(StringComparer.Ordinal).ToArray();
if (!actualSharedFiles.SequenceEqual(expectedSharedFiles, StringComparer.Ordinal))
{
    errors.Add($"Shared.Contracts public surface must contain only the three identities: [{string.Join(", ", actualSharedFiles)}]");
}
foreach (var source in Directory.EnumerateFiles(sharedContracts, "*.cs"))
{
    var content = File.ReadAllText(source);
    if (content.Contains("System.ComponentModel.DataAnnotations", StringComparison.Ordinal) ||
        content.Contains("Microsoft.EntityFrameworkCore", StringComparison.Ordinal))
    {
        errors.Add($"Shared.Contracts must not contain persistence annotations: {Path.GetFileName(source)}");
    }
}

foreach (var pureDecisionPath in new[]
{
    "src/LineHandling.Runtime/LineControl.cs",
    "src/LineHandling.Runtime/IntegratedLineDomain.cs",
    "src/LineHandling.Runtime/RegistrationAndCustomsDomain.cs",
    "src/Xray.Runtime/XrayCorrelationControl.cs",
    "src/Xray.Runtime/XrayOperationControl.cs",
    "src/PostalSorting.Runtime/PostalSortControl.cs",
})
{
    var pureDecision = File.ReadAllText(Path.Combine(
        root,
        pureDecisionPath.Replace('/', Path.DirectorySeparatorChar)));
    foreach (var forbidden in new[]
    {
        "DateTime.UtcNow",
        "DateTimeOffset.UtcNow",
        "Guid.NewGuid",
        "System.Environment",
        "System.IO",
        "System.Net",
        "Task.Run",
    })
    {
        if (pureDecision.Contains(forbidden, StringComparison.Ordinal))
        {
            errors.Add($"pure decision {pureDecisionPath} uses forbidden ambient capability: {forbidden}");
        }
    }
}

var postalDomainSources = Directory.EnumerateFiles(
        Path.Combine(root, "src", "PostalSorting.Runtime"),
        "*.cs")
    .Select(path => (Path: path, Content: File.ReadAllText(path)))
    .ToArray();
foreach (var source in postalDomainSources)
{
    foreach (var forbidden in new[]
    {
        "Microsoft.EntityFrameworkCore",
        "System.Net",
        "System.IO",
        "HttpClient",
        "TcpClient",
        "Modbus",
        "CenterRuntime.Host",
    })
    {
        if (source.Content.Contains(forbidden, StringComparison.Ordinal))
        {
            errors.Add($"Postal domain references infrastructure capability {forbidden}: {Path.GetFileName(source.Path)}");
        }
    }
}

var postalControl = File.ReadAllText(Path.Combine(root, "src", "PostalSorting.Runtime", "PostalSortControl.cs"));
foreach (var wildcard in new[] { "_ =>", "default =>", "var =>" })
{
    if (postalControl.Contains(wildcard, StringComparison.Ordinal))
    {
        errors.Add($"Postal native union consumer contains wildcard arm: {wildcard}");
    }
}
if (!postalControl.Contains("null => throw", StringComparison.Ordinal) ||
    !postalControl.Contains("internal union AdmissionDecision", StringComparison.Ordinal) ||
    !postalControl.Contains("internal union RouteSelectionDecision", StringComparison.Ordinal) ||
    !postalControl.Contains("internal union DispatchDecision", StringComparison.Ordinal))
{
    errors.Add("Postal operation-specific native unions must be internal and consumed with an explicit null arm.");
}

var runtimeSources = Directory.EnumerateFiles(
        Path.Combine(root, "src", "LineHandling.Runtime"),
        "*.cs")
    .Select(File.ReadAllText)
    .ToArray();
if (runtimeSources.Any(source => source.Contains("Channel.CreateUnbounded", StringComparison.Ordinal)))
{
    errors.Add("Line Handling runtime must not create an unbounded channel");
}

var lineController = File.ReadAllText(Path.Combine(
    root,
    "src",
    "LineHandling.Runtime",
    "LineController.cs"));
if (!lineController.Contains("SingleReader = true", StringComparison.Ordinal) ||
    !lineController.Contains("BoundedChannelOptions", StringComparison.Ordinal))
{
    errors.Add("LineController must retain a bounded single-reader input queue");
}

var integratedWorker = File.ReadAllText(Path.Combine(
    root,
    "src",
    "CenterRuntime.Host",
    "IntegratedCenterRuntimeWorker.cs"));
if (!integratedWorker.Contains("BoundedChannelOptions", StringComparison.Ordinal) ||
    !integratedWorker.Contains("SingleReader = singleReader", StringComparison.Ordinal))
{
    errors.Add("Integrated Center Runtime supervisor must use bounded owned loops.");
}

var integratedHost = File.ReadAllText(Path.Combine(root, "src", "CenterRuntime.Host", "IntegratedHost.cs"));
foreach (var forbidden in new[] { "EnsureCreated", "Migrate(", "MigrateAsync", "FileLineSnapshotStore", "InMemoryLineSnapshotStore" })
{
    if (integratedHost.Contains(forbidden, StringComparison.Ordinal) ||
        integratedWorker.Contains(forbidden, StringComparison.Ordinal))
    {
        errors.Add($"Integrated runtime must not migrate or select a fallback store: {forbidden}");
    }
}
if (!File.ReadAllText(Path.Combine(root, "src", "CenterRuntime.Host", "IntegratedCenterProfile.cs"))
        .Contains("forbids runtime downgrade", StringComparison.Ordinal))
{
    errors.Add("Integrated host must explicitly reject X-ray v1 downgrade.");
}

var physicalEffectSources = string.Join('\n',
    Directory.EnumerateFiles(Path.Combine(root, "src", "CenterRuntime.Postgres"), "*.cs").Select(File.ReadAllText)
        .Append(integratedWorker));
if (physicalEffectSources.Contains("Delivered", StringComparison.Ordinal))
{
    errors.Add("Physical effect lifecycle must not use Delivered.");
}

if (errors.Count > 0)
{
    foreach (var error in errors)
    {
        Console.Error.WriteLine($"ERROR: {error}");
    }
    return 1;
}

Console.WriteLine("Architecture checks passed: product projects do not reference simulator code.");
return 0;

static string FindRepositoryRoot(string start)
{
    for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
    {
        if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")))
        {
            return directory.FullName;
        }
    }

    throw new InvalidOperationException("Repository root not found.");
}

static void RequireReferences(
    string root,
    string relativeProject,
    string[] expectedReferences,
    List<string> errors)
{
    var project = Path.Combine(root, relativeProject.Replace('/', Path.DirectorySeparatorChar));
    var document = XDocument.Load(project);
    var actual = document.Descendants("ProjectReference")
        .Select(reference => (reference.Attribute("Include")?.Value ?? string.Empty).Replace('\\', '/'))
        .Order(StringComparer.Ordinal)
        .ToArray();
    var expected = expectedReferences.Order(StringComparer.Ordinal).ToArray();
    if (!actual.SequenceEqual(expected, StringComparer.Ordinal))
    {
        errors.Add(
            $"unexpected project references for {relativeProject}: " +
            $"[{string.Join(", ", actual)}]");
    }
}
