using System.Text.Json.Serialization;
using FbrInvoicing.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var migrate = args.Contains("--migrate");
var provisionAdmin = args.Contains("--provision-initial-admin");
var builder = WebApplication.CreateBuilder(args.Where(arg => arg is not "--migrate" and not "--provision-initial-admin").ToArray());
var developmentLogin = builder.Environment.IsDevelopment()
    && builder.Configuration.GetValue<bool>("DevelopmentLogin:Enabled");
var commandOnly = migrate || provisionAdmin;
var hostedPilot = builder.Configuration.GetValue<bool>("HostedPilot:Enabled");
var connectionString = builder.Configuration.GetConnectionString("Invoicing");
if (hostedPilot && string.IsNullOrWhiteSpace(connectionString)
    && builder.Configuration["HostedPilot:DatabaseUrl"] is { Length: > 0 } databaseUrl)
    connectionString = HostedPilot.FromDatabaseUrl(databaseUrl);

if (hostedPilot && (developmentLogin || !builder.Environment.IsProduction()))
    throw new InvalidOperationException("Hosted pilot mode requires Production and disables demo sign-in.");

if (hostedPilot && !commandOnly && string.IsNullOrWhiteSpace(connectionString))
{
    var waiting = builder.Build();
    waiting.MapGet("/", () => Results.Ok(new { service = "FBR Invoicing API", status = "database configuration pending" }));
    waiting.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
    waiting.MapGet("/health/ready", () => Results.Problem(statusCode: 503, title: "Database configuration pending"));
    await waiting.RunAsync();
    return;
}

builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("Set ConnectionStrings__Invoicing to the PostgreSQL connection string.");
builder.Services.AddDbContext<InvoicingDb>(options => options.UseNpgsql(connectionString));
builder.Services.AddScoped<IPasswordHasher<Account>, PasswordHasher<Account>>();
builder.Services.AddAuthorization();
builder.Services.AddHttpClient<SandboxValidator>(http =>
{
    http.Timeout = TimeSpan.FromSeconds(8);
    http.MaxResponseContentBufferSize = 256 * 1024;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddHttpClient<FbrReferences>(http =>
{
    http.Timeout = TimeSpan.FromSeconds(10);
    http.MaxResponseContentBufferSize = 16 * 1024 * 1024;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddHttpClient<FbrContactLookup>(http =>
{
    http.Timeout = TimeSpan.FromSeconds(8);
    http.MaxResponseContentBufferSize = 32 * 1024;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();

if (developmentLogin)
{
    builder.Services.AddAuthentication(IdentityConfiguration.DevelopmentScheme)
        .AddBearerToken(IdentityConfiguration.DevelopmentScheme, options =>
            options.BearerTokenExpiration = TimeSpan.FromMinutes(30));
}
else if (hostedPilot && !commandOnly)
{
    builder.Services.AddAuthentication(HostedPilot.Scheme)
        .AddBearerToken(HostedPilot.Scheme, options => options.BearerTokenExpiration = TimeSpan.FromMinutes(30));
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddFixedWindowLimiter("hosted-sign-in", limiter =>
        {
            limiter.PermitLimit = 30;
            limiter.Window = TimeSpan.FromMinutes(1);
            limiter.QueueLimit = 0;
        });
    });
}
else if (!commandOnly)
{
    var identity = IdentityConfiguration.Read(builder.Configuration);
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.Authority = identity.Authority;
            options.Audience = identity.Audience;
            options.MapInboundClaims = false;
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    var principal = context.Principal;
                    var scopes = principal?.FindFirst("scp")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (!Guid.TryParse(principal?.FindFirst("tid")?.Value, out var tenantId)
                        || tenantId != identity.TenantId
                        || !Guid.TryParse(principal?.FindFirst("oid")?.Value, out _)
                        || scopes?.Contains(identity.Scope, StringComparer.Ordinal) != true)
                    {
                        context.Fail("Invalid user identity or scope.");
                    }
                    return Task.CompletedTask;
                }
            };
        });
}

var app = builder.Build();

if (commandOnly)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<InvoicingDb>();
    if (migrate)
        await db.Database.MigrateAsync();
    if (provisionAdmin)
        await AccountSetup.ProvisionInitialAdministratorAsync(db, builder.Configuration);
    return;
}

app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();
if (hostedPilot)
{
    app.UseRateLimiter();
    await using var scope = app.Services.CreateAsyncScope();
    await HostedPilot.PrepareAsync(scope.ServiceProvider, builder.Configuration);
    app.MapPost("/api/v1/auth/sign-in", HostedPilot.SignIn).RequireRateLimiting("hosted-sign-in");
    app.MapGet("/", () => Results.Ok(new { service = "FBR Invoicing API", status = "hosted pilot" }));
}

app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", async (InvoicingDb db, ILogger<Program> logger, CancellationToken ct) =>
{
    try
    {
        await db.Companies.AnyAsync(ct);
        if (hostedPilot && !await db.Accounts.AnyAsync(x => x.Role == AccountRole.PlatformAdministrator
            && x.IsEnabled && x.HostedPasswordHash != null, ct))
            return Results.Problem(statusCode: 503, title: "Initial administrator configuration pending");
        return Results.Ok(new { status = "ready" });
    }
    catch (NpgsqlException exception)
    {
        logger.LogWarning("Database readiness check failed: {SqlState}", exception.SqlState);
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Database is not ready");
    }
});

if (developmentLogin)
{
    var demoPassword = builder.Configuration["DevelopmentLogin:SeedPassword"]
        ?? throw new InvalidOperationException("Set DevelopmentLogin__SeedPassword to a local test password.");
    await using var scope = app.Services.CreateAsyncScope();
    await AccountSetup.SeedDevelopmentAsync(scope.ServiceProvider, demoPassword);
    app.MapPost("/api/v1/development/sign-in", AccountEndpoints.DevelopmentSignIn);
}

var api = app.MapGroup("/api/v1").RequireAuthorization().AddEndpointFilter<AccountFilter>();
api.MapGet("/session", (HttpContext context) => Results.Ok(AccountEndpoints.View(context.GetAccount())));
api.MapAccountAdministration(developmentLogin, hostedPilot);
api.MapInvoiceDrafts();
api.MapContacts();
api.MapInvoiceSetup();
api.MapTodo();
api.MapWorkspace();

await app.RunAsync();
