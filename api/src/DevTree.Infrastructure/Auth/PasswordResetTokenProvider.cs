using DevTree.Domain;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DevTree.Infrastructure.Auth;

public class PasswordResetTokenProviderOptions : DataProtectionTokenProviderOptions
{
    public PasswordResetTokenProviderOptions()
    {
        Name = ProviderName;
        TokenLifespan = TimeSpan.FromMinutes(30); // reset links are short-lived (email confirmation keeps Identity's 1 day)
    }

    public const string ProviderName = "DevTreePasswordReset";
}

// Same Data Protection tokens as Identity's default provider, but with its own purpose and lifetime, so a
// reset link can never be used where a confirmation link is expected and expires much sooner.
public class PasswordResetTokenProvider(
    IDataProtectionProvider dataProtection,
    IOptions<PasswordResetTokenProviderOptions> options,
    ILogger<DataProtectorTokenProvider<User>> logger)
    : DataProtectorTokenProvider<User>(dataProtection, options, logger);
