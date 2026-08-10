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

var contracts = Path.Combine(root, "src", "LineHandling.Contracts");
var publicType = new Regex(@"^public\s+(?:(?:sealed|readonly|abstract)\s+)*(?:class|record|struct|enum|interface|union)\b", RegexOptions.Multiline);
foreach (var source in Directory.EnumerateFiles(contracts, "*.cs"))
{
    var count = publicType.Matches(File.ReadAllText(source)).Count;
    if (count != 1)
    {
        errors.Add($"contract file must declare exactly one public type: {Path.GetFileName(source)} ({count})");
    }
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
