using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CenterRuntime.Postgres;

public static class PostgresRegistration
{
    public static IServiceCollection AddCenterRuntimePostgres(
        this IServiceCollection services,
        string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.AddPooledDbContextFactory<CenterRuntimeDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsAssembly(typeof(CenterRuntimeDbContext).Assembly.FullName)));
        services.AddSingleton<TransitionStore>();
        services.AddSingleton<InboxStore>();
        services.AddSingleton<ProcessHistoryStore>();
        services.AddSingleton<SortPlanStore>();
        services.AddSingleton<PostalSortCaseStore>();
        services.AddSingleton<PostalMailboxStore>();
        services.AddSingleton<PostalOperationStore>();
        services.AddSingleton<PostalAuthorizationStore>();
        services.AddSingleton<PostalRestrictionStore>();
        services.AddSingleton<PostalEvidenceStore>();
        return services;
    }
}
