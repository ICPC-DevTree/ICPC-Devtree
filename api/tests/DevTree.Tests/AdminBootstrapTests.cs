using DevTree.Domain;
using DevTree.Infrastructure.Auth;
using DevTree.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DevTree.Tests;

// Admin pre-hijacking: a password set by an unknown party before the mailbox is proven must not survive
// into the Admin account.
public class AdminBootstrapTests
{
    private const string AdminEmail = "boss@example.com";

    private static async Task<(ServiceProvider Provider, UserManager<User> Users, AccountService Accounts)> SetUpAsync()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:AdminEmail"] = AdminEmail })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        services.AddSingleton<IConfiguration>(config);
        services.AddDbContext<DevTreeDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        services.AddIdentityCore<User>().AddRoles<Role>()
            .AddEntityFrameworkStores<DevTreeDbContext>().AddDefaultTokenProviders();
        services.AddScoped<AccountService>();
        var provider = services.BuildServiceProvider();

        var roles = provider.GetRequiredService<RoleManager<Role>>();
        foreach (var name in new[] { Role.Student, Role.Coach, Role.Admin })
            await roles.CreateAsync(new Role { Name = name });

        return (provider, provider.GetRequiredService<UserManager<User>>(), provider.GetRequiredService<AccountService>());
    }

    [Fact]
    public async Task IsAdminEmail_ignores_case_and_whitespace_and_rejects_others()
    {
        var (_, _, accounts) = await SetUpAsync();
        Assert.True(accounts.IsAdminEmail(" Boss@Example.com "));
        Assert.False(accounts.IsAdminEmail("other@example.com"));
        Assert.False(accounts.IsAdminEmail(null));
    }

    [Fact]
    public async Task Confirming_the_admin_email_discards_a_password_set_before_the_proof()
    {
        var (_, users, accounts) = await SetUpAsync();
        var squatter = new User { UserName = AdminEmail, Email = AdminEmail, DisplayName = "Squatter" };
        Assert.True((await users.CreateAsync(squatter, "Attacker-Pass-123!")).Succeeded);
        var stampBefore = squatter.SecurityStamp;

        squatter.EmailConfirmed = true; // what a valid confirmation link does
        await users.UpdateAsync(squatter);
        await accounts.OnEmailConfirmedAsync(squatter);

        var after = (await users.FindByEmailAsync(AdminEmail))!;
        Assert.False(await users.HasPasswordAsync(after));
        Assert.False(await users.CheckPasswordAsync(after, "Attacker-Pass-123!"));
        Assert.NotEqual(stampBefore, after.SecurityStamp);
        Assert.Contains(Role.Admin, await users.GetRolesAsync(after));
    }

    [Fact]
    public async Task Password_set_after_proof_through_a_reset_token_still_works()
    {
        var (_, users, accounts) = await SetUpAsync();
        var owner = new User { UserName = AdminEmail, Email = AdminEmail, DisplayName = "boss" };
        Assert.True((await users.CreateAsync(owner)).Succeeded);

        var token = await users.GeneratePasswordResetTokenAsync(owner);
        Assert.True((await users.ResetPasswordAsync(owner, token, "Owner-Pass-123!")).Succeeded);
        owner.EmailConfirmed = true;
        await users.UpdateAsync(owner);
        await accounts.EnsureRolesAsync(owner);

        var after = (await users.FindByEmailAsync(AdminEmail))!;
        Assert.True(await users.CheckPasswordAsync(after, "Owner-Pass-123!"));
        Assert.Contains(Role.Admin, await users.GetRolesAsync(after));
    }

    [Fact]
    public async Task Other_emails_keep_their_password_on_confirmation_and_never_become_admin()
    {
        var (_, users, accounts) = await SetUpAsync();
        var student = new User { UserName = "s@example.com", Email = "s@example.com", DisplayName = "Student" };
        Assert.True((await users.CreateAsync(student, "Student-Pass-123!")).Succeeded);

        student.EmailConfirmed = true;
        await users.UpdateAsync(student);
        await accounts.OnEmailConfirmedAsync(student);

        var after = (await users.FindByEmailAsync("s@example.com"))!;
        Assert.True(await users.CheckPasswordAsync(after, "Student-Pass-123!"));
        var roles = await users.GetRolesAsync(after);
        Assert.Contains(Role.Student, roles);
        Assert.DoesNotContain(Role.Admin, roles);
    }
}
