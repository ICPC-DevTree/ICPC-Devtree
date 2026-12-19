namespace DevTree.Application;

public enum AuthStatus { Success, InvalidCredentials, EmailNotConfirmed }

public record AuthResult(AuthStatus Status, string? Email = null);

// password: (email, password). mojoauth: (state id, one-time code).
public record AuthCredential(string Identifier, string Secret);

public interface IAuthProvider
{
    string Name { get; }

    // Sends a one-time code and returns its state id; null if unsupported or the provider failed.
    Task<string?> StartAsync(string email, CancellationToken ct);

    Task<AuthResult> AuthenticateAsync(AuthCredential credential, CancellationToken ct);
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken ct);
}
