using DevTree.Application;
using DevTree.Domain;
using Microsoft.AspNetCore.Identity;

namespace DevTree.Infrastructure.Auth;

public class PasswordAuthProvider(UserManager<User> users) : IAuthProvider
{
    public const string ProviderName = "password";
    public string Name => ProviderName;

    public Task<string?> StartAsync(string email, CancellationToken ct) => Task.FromResult<string?>(null);

    public async Task<AuthResult> AuthenticateAsync(AuthCredential credential, CancellationToken ct)
    {
        var invalid = new AuthResult(AuthStatus.InvalidCredentials);
        var user = await users.FindByEmailAsync(credential.Identifier);
        if (user is null)
        {
            // Spend the same hashing time, so response time does not reveal which emails exist.
            users.PasswordHasher.HashPassword(new User(), credential.Secret);
            return invalid;
        }

        if (await users.IsLockedOutAsync(user)) return invalid;

        if (!await users.CheckPasswordAsync(user, credential.Secret))
        {
            await users.AccessFailedAsync(user);
            return invalid;
        }

        await users.ResetAccessFailedCountAsync(user);

        // Only revealed to someone who already knows the password.
        return user.EmailConfirmed
            ? new AuthResult(AuthStatus.Success, user.Email)
            : new AuthResult(AuthStatus.EmailNotConfirmed);
    }
}
