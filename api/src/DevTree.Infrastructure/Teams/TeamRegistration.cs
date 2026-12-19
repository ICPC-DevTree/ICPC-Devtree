using DevTree.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DevTree.Infrastructure.Teams;

public static class TeamRegistration
{
    public static IServiceCollection AddDevTreeTeams(this IServiceCollection services, IConfiguration config)
    {
        var seconds = Math.Clamp(config.GetValue("Teams:InviteSeconds", 7 * 24 * 3600), 1, 30 * 24 * 3600);
        services.AddSingleton(new TeamOptions(TimeSpan.FromSeconds(seconds)));
        services.AddScoped<TeamService>();
        return services;
    }
}
