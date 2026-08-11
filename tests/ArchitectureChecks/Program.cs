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
    "src/LineHandling.Contracts/LineHandling.Contracts.csproj",
    [],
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
    ["../LineHandling.Contracts/LineHandling.Contracts.csproj"],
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

var publicType = new Regex(@"^public\s+(?:(?:sealed|readonly|abstract)\s+)*(?:class|record|struct|enum|interface|union)\b", RegexOptions.Multiline);
foreach (var contractProject in new[] { "LineHandling.Contracts", "Xray.Contracts" })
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

foreach (var pureDecisionPath in new[]
{
    "src/LineHandling.Runtime/LineControl.cs",
    "src/Xray.Runtime/XrayCorrelationControl.cs",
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
        .Select(reference => reference.Attribute("Include")?.Value ?? string.Empty)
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
