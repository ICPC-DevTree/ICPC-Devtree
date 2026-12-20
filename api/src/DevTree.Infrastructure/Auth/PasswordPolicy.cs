using DevTree.Domain;
using Microsoft.AspNetCore.Identity;

namespace DevTree.Infrastructure.Auth;

// Extra password rules on top of Identity's length and character-class rules. They only run when a password is
// chosen or changed, never when someone signs in, so existing accounts and their passwords keep working.
public class DevTreePasswordValidator : IPasswordValidator<User>
{
    // The most common leaked passwords. Compared after lower-casing and dropping everything but letters and digits.
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "password", "password1", "password12", "password123", "password1234", "passw0rd", "p4ssw0rd", "pa55word",
        "qwerty", "qwerty123", "qwertyuiop", "qwerty12345", "1qaz2wsx", "1q2w3e4r", "1q2w3e4r5t", "zaq12wsx",
        "123456", "1234567", "12345678", "123456789", "1234567890", "12345678910", "0123456789", "111111", "000000",
        "abc123", "abcd1234", "abcdefg123", "iloveyou", "iloveyou1", "welcome", "welcome1", "welcome123",
        "letmein", "letmein123", "admin", "admin123", "administrator", "adminadmin", "root", "toor", "changeme",
        "monkey", "dragon", "football", "baseball", "master", "sunshine", "princess", "trustno1", "superman",
        "batman", "starwars", "whatever", "freedom", "shadow", "michael", "jennifer", "login", "hello123",
        "icpc", "icpc2025", "icpc2026", "icpc123", "devtree", "devtree123", "devtree2026", "codeforces",
        "student", "student123", "coach123", "teacher", "university", "batu", "batu123", "egypt", "egypt123",
        "samsung", "internet", "computer", "secret", "secret123", "test1234", "testtest", "guest", "default",
    };

    public Task<IdentityResult> ValidateAsync(UserManager<User> manager, User user, string? password)
    {
        if (string.IsNullOrEmpty(password)) return Task.FromResult(IdentityResult.Success); // Identity reports empty itself

        var errors = new List<IdentityError>();
        var plain = Normalize(password);

        if (Common.Contains(plain) || Common.Any(c => c.Length >= 8 && plain.StartsWith(c, StringComparison.Ordinal) && plain.Length - c.Length <= 3))
            errors.Add(new IdentityError { Code = "PasswordTooCommon", Description = "This password is too common. Choose a less predictable one." });

        // A long run of one character or a plain sequence ("aaaaaaaa1!", "abcdefgh1!").
        if (plain.Length >= 8 && (plain.Distinct().Count() <= 2 || IsSequence(plain)))
            errors.Add(new IdentityError { Code = "PasswordTooSimple", Description = "This password is too simple. Avoid repeated or sequential characters." });

        var local = Normalize(user.Email?.Split('@')[0]);
        if (local.Length >= 4 && plain.Contains(local, StringComparison.Ordinal))
            errors.Add(new IdentityError { Code = "PasswordContainsEmail", Description = "The password must not contain your email name." });

        return Task.FromResult(errors.Count == 0 ? IdentityResult.Success : IdentityResult.Failed([.. errors]));
    }

    private static string Normalize(string? value) =>
        new((value ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static bool IsSequence(string s)
    {
        var step = s[1] - s[0];
        if (step is not (1 or -1)) return false;
        for (var i = 1; i < s.Length; i++) if (s[i] - s[i - 1] != step) return false;
        return true;
    }
}
