using DevTree.Application;
using DevTree.Domain;
using Microsoft.AspNetCore.Identity;

namespace DevTree.Infrastructure.Auth;

public class PasswordAuthProvider(UserManager<User> users) : IAuthProvider
{
    public const string ProviderName = "password";
    public string Name => ProviderName;

    // A real hash made once with the app's own hasher, so a fake check costs exactly what a real one does.
    private static readonly Lazy<string> DummyHash = new(() => new PasswordHasher<User>().HashPassword(new User(), "dummy-" + Guid.NewGuid()));

    public Task<string?> StartAsync(string email, CancellationToken ct) => Task.FromResult<string?>(null);

    public async Task<AuthResult> AuthenticateAsync(AuthCredential credential, CancellationToken ct)
    {
        var invalid = new AuthResult(AuthStatus.InvalidCredentials);
        var user = await users.FindByEmailAsync(credential.Identifier);

        // Unknown email, locked account, or an account with no password (code-only sign-in, admin not yet set up):
        // do the same hashing work and give the same answer, so neither the answer nor its timing reveals which.
        if (user is null || !await users.HasPasswordAsync(user) || await users.IsLockedOutAsync(user))
        {
            SpendHashTime(credential.Secret);
            return invalid;
        }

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

    private void SpendHashTime(string secret) =>
        users.PasswordHasher.VerifyHashedPassword(new User(), DummyHash.Value, secret);
}
