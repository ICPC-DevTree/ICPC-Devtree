using System.Net.Http.Json;
using System.Text.Json.Serialization;
using DevTree.Application;
using Microsoft.Extensions.Logging;

namespace DevTree.Infrastructure.Auth;

// Email OTP through MojoAuth's REST API. The API key stays on the server.
public class MojoAuthProvider(HttpClient http, ILogger<MojoAuthProvider> logger) : IAuthProvider
{
    public const string ProviderName = "mojoauth";
    public string Name => ProviderName;

    private sealed record SendResponse([property: JsonPropertyName("state_id")] string? StateId);
    private sealed record VerifyUser([property: JsonPropertyName("identifier")] string? Identifier);
    private sealed record VerifyResponse(
        [property: JsonPropertyName("authenticated")] bool Authenticated,
        [property: JsonPropertyName("user")] VerifyUser? User);

    public async Task<string?> StartAsync(string email, CancellationToken ct)
    {
        try
        {
            using var response = await http.PostAsJsonAsync("users/emailotp", new { email }, ct);
            if (response.IsSuccessStatusCode)
                return (await response.Content.ReadFromJsonAsync<SendResponse>(ct))?.StateId;
            logger.LogWarning("MojoAuth send failed with {Status}", (int)response.StatusCode);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            logger.LogWarning(e, "MojoAuth send failed");
        }
        return null;
    }

    public async Task<AuthResult> AuthenticateAsync(AuthCredential credential, CancellationToken ct)
    {
        try
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["state_id"] = credential.Identifier,
                ["OTP"] = credential.Secret,
            });
            using var response = await http.PostAsync("users/emailotp/verify", form, ct);
            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<VerifyResponse>(ct);
                // The email comes from MojoAuth, never from the browser.
                if (body is { Authenticated: true, User.Identifier: { Length: > 0 } email })
                    return new AuthResult(AuthStatus.Success, email);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            logger.LogWarning(e, "MojoAuth verify failed");
        }
        return new AuthResult(AuthStatus.InvalidCredentials);
    }
}
