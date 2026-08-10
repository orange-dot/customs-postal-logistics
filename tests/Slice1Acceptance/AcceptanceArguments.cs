namespace Slice1Acceptance;

internal sealed record AcceptanceArguments(
    string Mode,
    string ScenarioPath,
    string ArtifactsPath,
    string RunId,
    string? CenterUrl,
    string? PlantControlUrl)
{
    public static AcceptanceArguments Parse(string[] arguments)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < arguments.Length; index += 2)
        {
            if (index + 1 >= arguments.Length || !arguments[index].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException("Arguments must be --name value pairs.");
            }

            values.Add(arguments[index][2..], arguments[index + 1]);
        }

        var result = new AcceptanceArguments(
            Required(values, "mode"),
            Required(values, "scenario"),
            Required(values, "artifacts"),
            Required(values, "run-id"),
            values.GetValueOrDefault("center-url"),
            values.GetValueOrDefault("plant-control-url"));
        if (result.Mode is not ("virtual" or "docker"))
        {
            throw new ArgumentException("--mode must be virtual or docker.");
        }

        if (result.Mode == "docker" &&
            (string.IsNullOrWhiteSpace(result.CenterUrl) || string.IsNullOrWhiteSpace(result.PlantControlUrl)))
        {
            throw new ArgumentException("Docker mode requires center and plant control URLs.");
        }

        return result;
    }

    private static string Required(IReadOnlyDictionary<string, string> values, string name) =>
        values.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new ArgumentException($"--{name} is required.");
}
