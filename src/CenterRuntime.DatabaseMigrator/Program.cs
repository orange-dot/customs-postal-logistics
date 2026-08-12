using CenterRuntime.Postgres;
using Microsoft.EntityFrameworkCore;

var connectionString = Environment.GetEnvironmentVariable("CENTER_RUNTIME_POSTGRES");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("CENTER_RUNTIME_POSTGRES is required.");
    return 2;
}

var options = new DbContextOptionsBuilder<CenterRuntimeDbContext>()
    .UseNpgsql(connectionString)
    .Options;
await using var context = new CenterRuntimeDbContext(options);
await context.Database.MigrateAsync();
Console.WriteLine("Center Runtime PostgreSQL migrations applied.");
return 0;
