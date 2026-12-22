namespace CenterRuntime.Host;

public static class SimulationEvidence
{
    private const string ComponentsDirectory = "components";

    /// <summary>
    /// Lists the evidence of the run that owns the given component timeline,
    /// named relative to the run directory. Outside the run layout
    /// (<c>run/components/component</c>) only the component's own files are listed.
    /// </summary>
    public static IReadOnlyList<EvidenceFile> List(string componentTimelinePath)
    {
        var component = Directory.GetParent(Path.GetFullPath(componentTimelinePath));
        if (component is null)
        {
            return [];
        }

        if (component.Parent is not { Name: ComponentsDirectory, Parent: { } run } components)
        {
            return Describe(component, component, recurse: true);
        }

        return
        [
            .. Describe(run, run, recurse: false),
            .. Describe(run, components, recurse: true),
        ];
    }

    private static List<EvidenceFile> Describe(DirectoryInfo root, DirectoryInfo directory, bool recurse)
    {
        var files = new List<EvidenceFile>();
        if (!directory.Exists)
        {
            return files;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recurse,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var file in directory.EnumerateFiles("*", options))
        {
            // Components replace files while the run is active. Exists caches the
            // file status that Length then reads, so a vanished file is skipped.
            if (file.Exists)
            {
                files.Add(new EvidenceFile(
                    Path.GetRelativePath(root.FullName, file.FullName).Replace('\\', '/'),
                    file.Length));
            }
        }

        files.Sort((left, right) => string.CompareOrdinal(left.Name, right.Name));
        return files;
    }
}
