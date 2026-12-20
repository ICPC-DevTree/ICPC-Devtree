using DevTree.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;

namespace DevTree.Infrastructure.Auth;

public class AccountService(UserManager<User> users, IConfiguration config)
{
    // Creates or links the one User record for an email an external provider has verified.
    public async Task<User> LinkVerifiedEmailAsync(string email)
    {
        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            var name = email.Split('@')[0];
            user = new User
            {
                UserName = email, Email = email, EmailConfirmed = true,
                DisplayName = name[..Math.Min(name.Length, 100)],
            };
            Check(await users.CreateAsync(user));
        }
        else if (!user.EmailConfirmed)
        {
            // Someone may have pre-registered this address with their own password. Discard it.
            if (await users.HasPasswordAsync(user)) Check(await users.RemovePasswordAsync(user));
            user.EmailConfirmed = true;
            Check(await users.UpdateSecurityStampAsync(user));
        }
        return user;
    }

    // True for the operator-configured bootstrap admin address (Auth:AdminEmail).
    public bool IsAdminEmail(string? email)
    {
        var admin = config["Auth:AdminEmail"];
        return !string.IsNullOrWhiteSpace(admin) && !string.IsNullOrWhiteSpace(email)
            && string.Equals(email.Trim(), admin.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    // Called once a confirmation link has proven the mailbox. For the admin address, any password that was
    // set before that proof came from an unknown party (self-registration), so it is discarded and the
    // security stamp rotated. The owner sets a password afterwards through the emailed reset link or a code.
    public async Task OnEmailConfirmedAsync(User user)
    {
        if (IsAdminEmail(user.Email))
        {
            if (await users.HasPasswordAsync(user)) Check(await users.RemovePasswordAsync(user));
            Check(await users.UpdateSecurityStampAsync(user));
        }
        await EnsureRolesAsync(user);
    }

    public async Task EnsureRolesAsync(User user)
    {
        var roles = await users.GetRolesAsync(user);
        if (roles.Count == 0) Check(await users.AddToRoleAsync(user, Role.Student));

        // Bootstraps the first admin, only once the address is proven.
        if (user.EmailConfirmed && !roles.Contains(Role.Admin) && IsAdminEmail(user.Email))
            Check(await users.AddToRoleAsync(user, Role.Admin));
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join("; ", result.Errors.Select(e => e.Code)));
    }
}
