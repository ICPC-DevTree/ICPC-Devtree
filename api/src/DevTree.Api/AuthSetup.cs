using System.Security.Claims;
using System.Threading.RateLimiting;
using DevTree.Api.Middleware;
using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Auth;
using DevTree.Infrastructure.Email;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;

namespace DevTree.Api;

public static class Policies
{
    public const string CoachOnly = "CoachOnly";
    public const string AdminOnly = "AdminOnly";
    public const string AuthRate = "auth";
    public const string EmailRate = "email";
    public const string LlmRate = "llm";
    public const string SearchRate = "search";
    public const string RunRate = "run";
    public const string SubmitRate = "submit";
    public const string ProblemSearchRate = "problem-search";
    public const string StatementRate = "statement";
    public const string ImportRate = "import";
}

public static class AuthSetup
{
    // Set at sign-in and carried through every cookie renewal: the moment the session began, in Unix seconds.
    public const string SessionStartKey = "devtree.session_start";

    // The caller adds the user store (EF in the app).
    public static IdentityBuilder AddDevTreeAuth(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var config = builder.Configuration;
        var dev = builder.Environment.IsDevelopment();
        var secure = dev ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;

        var identity = services.AddIdentityCore<User>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.User.AllowedUserNameCharacters = ""; // the user name is the email
                o.SignIn.RequireConfirmedEmail = true;
                o.Password.RequiredLength = 10;
                o.Password.RequireDigit = o.Password.RequireLowercase = o.Password.RequireUppercase = o.Password.RequireNonAlphanumeric = true;
                o.Password.RequiredUniqueChars = 5;
                o.Lockout.AllowedForNewUsers = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.Tokens.PasswordResetTokenProvider = PasswordResetTokenProviderOptions.ProviderName;
            })
            .AddRoles<Role>()
            .AddSignInManager()
            .AddDefaultTokenProviders()
            .AddTokenProvider<PasswordResetTokenProvider>(PasswordResetTokenProviderOptions.ProviderName)
            .AddPasswordValidator<DevTreePasswordValidator>();

        // The cookie slides (7 days without use ends the session) but a session also has an absolute limit, so a cookie
        // that is kept alive by use, or copied, cannot work forever. Auth:SessionMaxDays changes the limit.
        var maxSession = TimeSpan.FromDays(Math.Clamp(config.GetValue("Auth:SessionMaxDays", 30), 1, 365));

        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.ConfigureApplicationCookie(o =>
        {
            o.Cookie.Name = "devtree.auth";
            o.Cookie.Path = "/";
            o.Cookie.HttpOnly = true;                 // not readable by scripts
            o.Cookie.SameSite = SameSiteMode.Strict;  // never sent with a request started by another site
            o.Cookie.SecurePolicy = secure;           // https only (Development may use http)
            o.Cookie.IsEssential = true;
            o.ExpireTimeSpan = TimeSpan.FromDays(7);
            o.SlidingExpiration = true;
            // An API answers with status codes, not redirects. (Keep the other default events.)
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };

            // Runs on every request, before Identity's own security-stamp check (kept as the default handler).
            var checkStamp = o.Events.OnValidatePrincipal;
            o.Events.OnValidatePrincipal = async c =>
            {
                if (SessionExpired(c.Properties, maxSession))
                {
                    c.RejectPrincipal();
                    await c.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                    return;
                }
                if (checkStamp is not null) await checkStamp(c);
            };
        });
        // A password change/reset, a logout or "sign out everywhere" rotates the security stamp; copies of the old cookie stop working
        // at the next check, which is at most this long after they were issued or last checked.
        services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromSeconds(15));

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.CoachOnly, p => p.RequireRole(Role.Coach, Role.Admin))
            .AddPolicy(Policies.AdminOnly, p => p.RequireRole(Role.Admin));

        services.AddAntiforgery(o =>
        {
            o.HeaderName = "X-CSRF-TOKEN";
            o.Cookie.Name = "devtree.csrf";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = secure;
        });

        // First line of defence, inside each instance and without touching the database. The limits that must hold across
        // instances (per account, per mailbox, AI, code runs, statement downloads) are counted in the shared store
        // (IUsageLimiter) by the controllers and services themselves. All numbers can be changed with RateLimits:<Name>.
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (context, ct) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                await context.HttpContext.Response.WriteAsJsonAsync(new { status = 429, title = "Too many requests. Wait a moment and try again." }, ct);
            };

            int Limit(string name, int fallback) => Math.Clamp(config.GetValue($"RateLimits:{name}", fallback), 1, 100_000);

            // A blanket limit for the whole API, per user (or per client address when not signed in).
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(c =>
                c.Request.Path.StartsWithSegments("/api")
                    ? RateLimitPartition.GetFixedWindowLimiter(ClientKey.UserOrIp(c),
                        _ => new FixedWindowRateLimiterOptions { PermitLimit = Limit("ApiPerMinute", 600), Window = TimeSpan.FromMinutes(1) })
                    : RateLimitPartition.GetNoLimiter("other"));

            o.AddPolicy(Policies.AuthRate, c => PerIp(c, Limit("AuthPerIpPerMinute", 30), TimeSpan.FromMinutes(1)));
            o.AddPolicy(Policies.EmailRate, c => PerIp(c, Limit("EmailPerIpPer10Minutes", 5), TimeSpan.FromMinutes(10)));
            // AI calls cost money: limit each signed-in user, not each address.
            o.AddPolicy(Policies.LlmRate, c => PerUser(c, Limit("AiPerUserPerMinute", 5), TimeSpan.FromMinutes(1)));
            // Web searches (SerpApi) have a small quota: limit each signed-in user.
            o.AddPolicy(Policies.SearchRate, c => PerUser(c, Limit("ResourcesPerUserPerMinute", 10), TimeSpan.FromMinutes(1)));
            o.AddPolicy(Policies.RunRate, c => PerUser(c, Limit("RunPerUserPerMinute", 20), TimeSpan.FromMinutes(1)));
            o.AddPolicy(Policies.SubmitRate, c => PerUser(c, Limit("SubmitPerUserPerMinute", 20), TimeSpan.FromMinutes(1)));
            o.AddPolicy(Policies.ProblemSearchRate, c => PerUser(c, Limit("ProblemSearchPerMinute", 120), TimeSpan.FromMinutes(1)));
            o.AddPolicy(Policies.StatementRate, c => PerUser(c, Limit("StatementPerMinute", 60), TimeSpan.FromMinutes(1)));
            o.AddPolicy(Policies.ImportRate, c => PerUser(c, Limit("ImportPerUserPerMinute", 10), TimeSpan.FromMinutes(1)));
        });

        // Persisted keys keep sessions and emailed links valid across restarts.
        var keys = config["DataProtection:Path"];
        var protection = services.AddDataProtection().SetApplicationName("icpc-devtree");
        if (!string.IsNullOrWhiteSpace(keys)) protection.PersistKeysToFileSystem(new DirectoryInfo(Path.GetFullPath(keys, builder.Environment.ContentRootPath)));

        services.AddScoped<AccountService>();
        services.AddScoped<IAuthProvider, PasswordAuthProvider>();

        if (config.GetValue<bool>("MojoAuth:Enabled"))
        {
            var apiKey = Require(config, "MojoAuth:ApiKey");
            services.AddHttpClient<MojoAuthProvider>(http =>
            {
                http.BaseAddress = new Uri((config["MojoAuth:BaseUrl"] ?? "https://api.mojoauth.com").TrimEnd('/') + "/");
                http.Timeout = TimeSpan.FromSeconds(10);
                http.DefaultRequestHeaders.Add("X-API-Key", apiKey);
                if (config["MojoAuth:ApiSecret"] is { Length: > 0 } secret)
                    http.DefaultRequestHeaders.Add("X-API-Secret", secret);
            });
            services.AddTransient<IAuthProvider>(sp => sp.GetRequiredService<MojoAuthProvider>());
        }

        // Links in emails come from config, never from the request's Host header.
        var publicUrl = Require(config, "App:PublicUrl");
        // Secure cookies and emailed links need https; plain http is only accepted for this computer (localhost).
        if (!dev && (!Uri.TryCreate(publicUrl, UriKind.Absolute, out var parsedUrl)
                     || (parsedUrl.Scheme != Uri.UriSchemeHttps && !parsedUrl.IsLoopback)))
            throw new InvalidOperationException("App:PublicUrl must be an https address (http is accepted only for localhost).");

        // The real sender is wrapped in a background queue, so response time does not depend on mail delivery.
        IEmailSender Inner(IServiceProvider sp) =>
            !string.IsNullOrWhiteSpace(config["Smtp:Host"]) ? new SmtpEmailSender(config)
            // Only Development may write messages (and their secret links) to the log. Smtp:AllowLogOnly is ignored.
            : dev ? ActivatorUtilities.CreateInstance<LogEmailSender>(sp)
            : ActivatorUtilities.CreateInstance<UnconfiguredEmailSender>(sp);

        if (!string.IsNullOrWhiteSpace(config["Smtp:Host"])) Require(config, "Smtp:From");
        // A short pause between messages keeps a burst under the SMTP provider's per-second limits (Email:PauseMilliseconds).
        var pause = TimeSpan.FromMilliseconds(Math.Clamp(config.GetValue("Email:PauseMilliseconds", 500), 0, 10_000));
        services.AddSingleton<EmailThrottle>();
        services.AddSingleton(sp => new BackgroundEmailSender(Inner(sp), sp.GetRequiredService<ILogger<BackgroundEmailSender>>(), pause));
        services.AddHostedService(sp => sp.GetRequiredService<BackgroundEmailSender>());
        services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<BackgroundEmailSender>());

        return identity;
    }

    public static void UseDevTreePipeline(this WebApplication app)
    {
        // Only enable behind a proxy that is the sole way to reach the API (see docker-compose). X-Forwarded-For/-Proto are
        // honoured ONLY when the request comes from a listed proxy (ForwardedHeaders:KnownProxies) or network
        // (ForwardedHeaders:KnownNetworks, CIDR). Both lists are comma-separated. Anyone else's headers are ignored, so a
        // client cannot forge its address (rate limits, logs) or its scheme. Enabled without a list is a startup error.
        if (app.Configuration.GetValue<bool>("ForwardedHeaders:Enabled"))
        {
            var forwarded = new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
                ForwardLimit = 1, // exactly one trusted hop: the reverse proxy
            };
            forwarded.KnownNetworks.Clear(); // drop the built-in loopback defaults; only what is configured is trusted
            forwarded.KnownProxies.Clear();

            foreach (var raw in SplitList(app.Configuration["ForwardedHeaders:KnownProxies"]))
            {
                if (!System.Net.IPAddress.TryParse(raw, out var ip) || System.Net.IPAddress.Any.Equals(ip) || System.Net.IPAddress.IPv6Any.Equals(ip))
                    throw new InvalidOperationException($"ForwardedHeaders:KnownProxies contains an invalid address: '{raw}'.");
                forwarded.KnownProxies.Add(ip);
            }
            foreach (var raw in SplitList(app.Configuration["ForwardedHeaders:KnownNetworks"]))
            {
                var parts = raw.Split('/', 2);
                if (parts.Length != 2 || !System.Net.IPAddress.TryParse(parts[0], out var net)
                    || !int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var prefix)
                    || prefix < 1 || prefix > (net.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 128 : 32))
                    throw new InvalidOperationException($"ForwardedHeaders:KnownNetworks contains an invalid or too broad network: '{raw}' (use CIDR such as 172.28.250.0/24).");
                forwarded.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(net, prefix));
            }
            if (forwarded.KnownProxies.Count == 0 && forwarded.KnownNetworks.Count == 0)
                throw new InvalidOperationException("ForwardedHeaders:Enabled needs ForwardedHeaders:KnownProxies or ForwardedHeaders:KnownNetworks: refusing to trust forwarded headers from every source.");
            app.UseForwardedHeaders(forwarded);
        }

        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseCors();
        app.UseAuthentication();
        app.UseRateLimiter();
        app.UseMiddleware<CsrfMiddleware>();
        app.UseAuthorization();
    }

    private static string[] SplitList(string? value) =>
        (value ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // A cookie without the start marker (issued before it existed) is treated as expired: its owner signs in once more.
    private static bool SessionExpired(AuthenticationProperties? properties, TimeSpan max)
    {
        if (properties is null || !properties.Items.TryGetValue(SessionStartKey, out var raw)
            || !long.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var started)
            || started is <= 0 or > 253_402_300_799)
            return true;
        var age = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(started);
        return age >= max || age < TimeSpan.FromMinutes(-5);
    }

    private static RateLimitPartition<string> PerIp(HttpContext c, int permits, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(
            "ip:" + ClientKey.Ip(c),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window });

    private static RateLimitPartition<string> PerUser(HttpContext c, int permits, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(
            ClientKey.UserOrIp(c),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window });

    private static string Require(IConfiguration config, string key) =>
        config[key] is { Length: > 0 } value ? value : throw new InvalidOperationException($"Missing setting '{key}'.");
}
