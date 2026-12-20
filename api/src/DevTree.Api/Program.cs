using DevTree.Api;
using DevTree.Api.Middleware;
using DevTree.Infrastructure;
using DevTree.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

// Hosting secrets (connection string, SMTP password...) live in a git-ignored file next to the app.
builder.Configuration.AddJsonFile("appsettings.Secrets.json", optional: true, reloadOnChange: false);

// `dotnet DevTree.Api.dll migrate` applies migrations and exits (use this in Production).
if (args.Contains("migrate"))
{
    await DatabaseSetup.MigrateAsync(builder.Configuration, seed: builder.Environment.IsDevelopment(), production: !builder.Environment.IsDevelopment());
    return 0;
}

if (args.Contains("seed-demo"))
    return await DatabaseSetup.SeedDemoAsync(builder.Configuration, production: !builder.Environment.IsDevelopment());

// Every request body is small unless an action asks for more (RequestSizeLimit on the few that need it).
const long DefaultMaxBody = 1_048_576;
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = DefaultMaxBody);
builder.Services.Configure<Microsoft.AspNetCore.Builder.IISServerOptions>(o => o.MaxRequestBodySize = DefaultMaxBody);

builder.Services.AddInfrastructure(builder.Configuration, production: !builder.Environment.IsDevelopment());
builder.AddDevTreeAuth().AddEntityFrameworkStores<DevTreeDbContext>();
builder.Services.AddControllers().ConfigureApiBehaviorOptions(o =>
    // Binding errors from the JSON parser name internal types and paths; send a fixed text for them, keep our own validation messages.
    o.InvalidModelStateResponseFactory = ctx =>
    {
        var errors = ctx.ModelState.Where(e => e.Value is { Errors.Count: > 0 }).ToDictionary(
            e => e.Key,
            e => e.Value!.Errors
                .Select(x => x.Exception is not null || string.IsNullOrWhiteSpace(x.ErrorMessage) || x.ErrorMessage.Contains(" Path: ", StringComparison.Ordinal)
                    ? "The value is not valid." : x.ErrorMessage)
                .Distinct().ToArray());
        return new Microsoft.AspNetCore.Mvc.BadRequestObjectResult(new Microsoft.AspNetCore.Mvc.ValidationProblemDetails(errors)
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "One or more validation errors occurred.",
        });
    });
builder.Services.AddSignalR(o =>
{
    o.MaximumReceiveMessageSize = 4 * 1024;        // the hub only receives a contest number
    o.MaximumParallelInvocationsPerClient = 1;
    o.EnableDetailedErrors = false;
});
builder.Services.AddSingleton<DevTree.Api.Hubs.ScoreboardService>();
builder.Services.AddSingleton<DevTree.Api.Hubs.ScoreboardSubscriptions>();
builder.Services.AddSingleton<DevTree.Application.IScoreboardNotifier, DevTree.Api.Hubs.HubScoreboardNotifier>();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHealthChecks().AddDbContextCheck<DevTreeDbContext>(tags: ["ready"]);

var origins = builder.Configuration["Cors:Origins"]?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

var app = builder.Build();

// Development always prepares the database. In Production set Database:AutoMigrate=true (shared hosting has no
// separate migrate step). Database:Seed=true also loads the starter problem library (idempotent).
if (app.Environment.IsDevelopment())
    await DatabaseSetup.MigrateAsync(app.Configuration, seed: true, production: false);
else if (app.Configuration.GetValue<bool>("Database:AutoMigrate"))
{
    try { await DatabaseSetup.MigrateAsync(app.Configuration, seed: app.Configuration.GetValue<bool>("Database:Seed"), production: true); }
    catch (Exception ex)
    {
        // Do not crash the site (IIS would only show "500.30"): log it and let /health/ready report the problem.
        app.Logger.LogError(ex, "Database setup failed at startup.");
    }
}

app.UseDevTreePipeline();

// The React app is served by this same site (wwwroot), so the browser talks to one origin: cookies and CSRF just work.
app.UseDefaultFiles();
app.UseStaticFiles();

if (app.Configuration.GetValue("Swagger:Enabled", app.Environment.IsDevelopment()))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();
app.MapHub<DevTree.Api.Hubs.ScoreboardHub>("/hubs/scoreboard");
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });

// Client-side routes (/progress, /editorials ...) fall back to index.html. Unknown API paths stay real 404s.
app.MapFallback(async ctx =>
{
    var path = ctx.Request.Path;
    var index = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
    if (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs") || path.StartsWithSegments("/health")
        || path.StartsWithSegments("/swagger") || !index.Exists)
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    ctx.Response.ContentType = "text/html; charset=utf-8";
    ctx.Response.Headers.CacheControl = "no-cache";
    await ctx.Response.SendFileAsync(index);
});

app.Run();

return 0;
