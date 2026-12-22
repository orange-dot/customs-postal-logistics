using CenterRuntime.Host;

namespace LineHandlingChecks;

internal static class EvidenceChecks
{
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), $"cpl-evidence-{Guid.NewGuid():N}");
        try
        {
            var run = Path.Combine(root, "run");
            var timeline = Path.Combine(run, "components", "center", "timeline.ndjson");
            Check.True(SimulationEvidence.List(timeline).Count == 0, "a run without files must list no evidence");

            Write(Path.Combine(root, "outside.json"), "outside");
            Write(Path.Combine(run, "run-manifest.json"), "{}");
            Write(timeline, "center");
            Write(Path.Combine(run, "components", "plant", "timeline.ndjson"), "plant");
            Write(Path.Combine(run, "components", "plant", "logs", "plantd.log"), "log");
            Check.True(
                SimulationEvidence.List(timeline).SequenceEqual(
                [
                    new EvidenceFile("run-manifest.json", 2),
                    new EvidenceFile("components/center/timeline.ndjson", 6),
                    new EvidenceFile("components/plant/logs/plantd.log", 3),
                    new EvidenceFile("components/plant/timeline.ndjson", 5),
                ]),
                "evidence must cover the bundle and every component under distinct names");

            var standalone = Path.Combine(root, "artifacts", "center-runtime", "timeline.ndjson");
            Write(standalone, "own");
            Check.True(
                SimulationEvidence.List(standalone).SequenceEqual([new EvidenceFile("timeline.ndjson", 3)]),
                "a standalone runtime must list only its own files");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
