using CenterRuntime.Postgres;
using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

var connectionString = Environment.GetEnvironmentVariable("CENTER_RUNTIME_POSTGRES");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("CENTER_RUNTIME_POSTGRES is required.");
    return 2;
}

var options = new DbContextOptionsBuilder<CenterRuntimeDbContext>()
    .UseNpgsql(connectionString)
    .Options;
await using (var context = new CenterRuntimeDbContext(options))
{
    await context.Database.MigrateAsync();
}

if (args.Length == 0)
{
    Console.WriteLine("Center Runtime PostgreSQL migrations applied.");
    return 0;
}

var factory = new PooledDbContextFactory<CenterRuntimeDbContext>(options);
if (args is ["sort-plan", "import", .. var importArguments])
{
    var values = ParseOptions(importArguments);
    var file = Required(values, "file");
    var canonical = SortPlanCanonicalizer.ParseAndCanonicalize(await File.ReadAllBytesAsync(file));
    var plannedPorts = Required(values, "planned-ports")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(value => new PhysicalSortPort(ushort.Parse(value, System.Globalization.CultureInfo.InvariantCulture)))
        .ToArray();
    var reviewed = new ReviewedCenterProfile(
        Required(values, "center-profile"),
        Required(values, "topology-digest").ToLowerInvariant(),
        new PhysicalSortPort(ushort.Parse(Required(values, "exception-port"), System.Globalization.CultureInfo.InvariantCulture)),
        plannedPorts);
    var store = new SortPlanStore(factory);
    var result = await store.ImportAsync(canonical, reviewed, DateTimeOffset.UtcNow, CancellationToken.None);
    Console.WriteLine($"sort-plan import {result.Disposition}: checksum={result.Checksum} detail={result.Detail}");
    return result.Disposition is SortPlanImportDisposition.Imported or SortPlanImportDisposition.Idempotent ? 0 : 1;
}

if (args is ["sort-plan", "revoke", .. var revokeArguments])
{
    var values = ParseOptions(revokeArguments);
    var store = new SortPlanStore(factory);
    var result = await store.RevokeAsync(
        Required(values, "center-profile"),
        new SortPlanId(Required(values, "plan-id")),
        new SortPlanVersion(Required(values, "plan-version")),
        Required(values, "checksum").ToLowerInvariant(),
        values.GetValueOrDefault("reason", "emergency-disable"),
        DateTimeOffset.UtcNow,
        CancellationToken.None);
    Console.WriteLine($"sort-plan revoke {result.Disposition}: detail={result.Detail}");
    return result.Disposition is SortPlanRevokeDisposition.Revoked or SortPlanRevokeDisposition.AlreadyRevoked ? 0 : 1;
}

Console.Error.WriteLine("Usage: [sort-plan import ... | sort-plan revoke ...]");
return 2;

static Dictionary<string, string> ParseOptions(string[] arguments)
{
    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var index = 0; index < arguments.Length; index += 2)
    {
        if (index + 1 >= arguments.Length || !arguments[index].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException("Sort plan options must use --name value pairs.");
        }
        if (!values.TryAdd(arguments[index][2..], arguments[index + 1]))
        {
            throw new ArgumentException($"Duplicate option {arguments[index]}.");
        }
    }
    return values;
}

static string Required(IReadOnlyDictionary<string, string> values, string name) =>
    values.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
        ? value
        : throw new ArgumentException($"--{name} is required.");
