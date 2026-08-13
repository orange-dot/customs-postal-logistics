using System.Text.Json;
using Slice4Evidence;

var arguments = ParseArguments(args);
var scenarioPath = Require(arguments, "scenario");
var outputPath = Require(arguments, "output");
var scenario = JsonSerializer.Deserialize<Slice4Scenario>(
    await File.ReadAllTextAsync(scenarioPath).ConfigureAwait(false),
    Slice4Json.Options)
    ?? throw new InvalidOperationException("Slice 4 scenario is empty.");
var result = new Slice4ScenarioExecutor(scenario).Execute();
var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
if (directory is not null)
{
    Directory.CreateDirectory(directory);
}
await File.WriteAllTextAsync(
    outputPath,
    JsonSerializer.Serialize(result, Slice4Json.Options) + Environment.NewLine).ConfigureAwait(false);
if (result.Verdicts.Any(item => item.Status != "pass"))
{
    foreach (var verdict in result.Verdicts.Where(item => item.Status != "pass"))
    {
        Console.Error.WriteLine($"{verdict.Name}: {verdict.Detail}");
    }
    return 1;
}
Console.WriteLine($"Slice 4 executed observations written to {outputPath}.");
return 0;

static Dictionary<string, string> ParseArguments(string[] values)
{
    var result = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var index = 0; index < values.Length; index += 2)
    {
        if (index + 1 >= values.Length || !values[index].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException("Arguments must be --name value pairs.");
        }
        result.Add(values[index][2..], values[index + 1]);
    }
    return result;
}

static string Require(IReadOnlyDictionary<string, string> values, string name) =>
    values.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
        ? value
        : throw new ArgumentException($"--{name} is required.");
