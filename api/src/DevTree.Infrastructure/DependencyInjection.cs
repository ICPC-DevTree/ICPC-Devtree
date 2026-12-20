using DevTree.Application;
using Microsoft.Extensions.DependencyInjection.Extensions;
using DevTree.Infrastructure.Arena;
using DevTree.Infrastructure.Caching;
using DevTree.Infrastructure.Graph;
using DevTree.Infrastructure.Limits;
using DevTree.Infrastructure.Resources;
using DevTree.Infrastructure.Import;
using DevTree.Infrastructure.Persistence;
using DevTree.Infrastructure.Llm;
using DevTree.Infrastructure.Sync;
using DevTree.Infrastructure.Teams;
using DevTree.Infrastructure.Telegram;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DevTree.Infrastructure;

public static class DependencyInjection
{
    // production = any environment except Development: the database connection must then verify the server certificate.
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config, bool production = false)
    {
        services.AddDbContext<DevTreeDbContext>(o => o.UseDevTreeSqlServer(Require(config, "Default"), production));
        services.AddScoped<IStatsService, StatsService>();
        services.AddScoped<IProblemStore, EfProblemStore>();
        services.AddDevTreeLimits();
        // The library has its own caches of fixed size (browsing pages, and a smaller one for free-text searches),
        // so nothing a visitor types can crowd out other parts of the app that use the shared memory cache.
        services.AddSingleton(sp => new ProblemLibraryCache(
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1500 }),
            sp.GetRequiredService<TimeProvider>(),
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 400 })));
        services.AddHttpClient<ICodeforcesClient, CodeforcesClient>(http =>
        {
            http.BaseAddress = new Uri("https://codeforces.com/api/");
            http.Timeout = TimeSpan.FromSeconds(60);
        })
        // A fixed host only: never follow a redirect to somewhere else (SSRF hardening).
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
        .AddHttpMessageHandler(() => new CodeforcesThrottle());
        // Problem importing for the Arena. One provider per platform; add new platforms here.
        services.AddHttpClient<CodeforcesImportProvider>(http =>
        {
            http.BaseAddress = new Uri("https://codeforces.com/api/");
            http.Timeout = TimeSpan.FromSeconds(30);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
        .AddHttpMessageHandler(() => new CodeforcesThrottle());
        services.AddTransient<IProblemImportProvider>(sp => sp.GetRequiredService<CodeforcesImportProvider>());
        services.AddTransient<ProblemImportService>();
        services.AddScoped<ISubmissionStore, EfSubmissionStore>();
        services.AddDevTreeSync();
        services.AddDevTreeLlm(config);
        services.AddDevTreeGraph(config);
        services.AddDevTreeResources(config);
        services.AddScoped<ITeamStore, EfTeamStore>();
        services.AddScoped<ITeamInviteStore, EfTeamInviteStore>();
        services.AddScoped<ITeamManagementStore, EfTeamManagementStore>();
        services.AddScoped<TeamManagementService>();
        services.AddDevTreeTeams(config);
        services.AddScoped<ITelegramStore, EfTelegramStore>();
        services.AddScoped<ICoachStore, EfCoachStore>();
        services.AddScoped<IArenaStore, EfArenaStore>();
        services.AddDevTreeArena(config);
        services.AddHttpClient(StatementFetcher.ClientName, http =>
        {
            http.Timeout = TimeSpan.FromSeconds(15);
            http.MaxResponseContentBufferSize = 3 * 1024 * 1024;
        })
        // Redirects are checked by hand (same host only). Requests to codeforces.com share the application-wide
        // "one request every two seconds" throttle with the Codeforces API clients.
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
        .AddHttpMessageHandler(() => new CodeforcesThrottle("codeforces.com"));
        services.AddSingleton<StatementFetcher>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddDevTreeTelegram(config);
        return services;
    }

    public static DbContextOptionsBuilder UseDevTreeSqlServer(this DbContextOptionsBuilder o, string connectionString, bool production = false) =>
        o.UseSqlServer(production ? HardenConnectionString(connectionString) : connectionString, sql => { sql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(3), null); sql.CommandTimeout(20); });

    // Outside Development the link to SQL Server is always encrypted and the server certificate is always checked,
    // whatever the configured string says (a leftover TrustServerCertificate=True is switched off, not obeyed).
    public static string HardenConnectionString(string connectionString)
    {
        var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString)
        {
            Encrypt = Microsoft.Data.SqlClient.SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = false,
        };
        return builder.ConnectionString;
    }

    public static string Require(IConfiguration config, string name)
    {
        var value = config.GetConnectionString(name);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"Missing connection string '{name}' (env var ConnectionStrings__{name} or user-secrets).")
            : value;
    }
}
