using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CenterRuntime.Postgres;

public sealed class DesignTimeContextFactory : IDesignTimeDbContextFactory<CenterRuntimeDbContext>
{
    public CenterRuntimeDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("CENTER_RUNTIME_POSTGRES") ??
            "Host=127.0.0.1;Port=55432;Database=center_runtime;Username=center_runtime;Password=simulation-only";
        var options = new DbContextOptionsBuilder<CenterRuntimeDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        return new CenterRuntimeDbContext(options);
    }
}
