using System.Text.Json.Serialization;
using FbrInvoicing.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var migrate = args.Contains("--migrate");
var provisionAdmin = args.Contains("--provision-initial-admin");
var builder = WebApplication.CreateBuilder(args.Where(arg => arg is not "--migrate" and not "--provision-initial-admin").ToArray());
var developmentLogin = builder.Environment.IsDevelopment()
    && builder.Configuration.GetValue<bool>("DevelopmentLogin:Enabled");
var commandOnly = migrate || provisionAdmin;

builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));
var connectionString = builder.Configuration.GetConnectionString("Invoicing")
    ?? throw new InvalidOperationException("Set ConnectionStrings__Invoicing to the PostgreSQL connection string.");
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

app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", async (InvoicingDb db, ILogger<Program> logger, CancellationToken ct) =>
{
    try
    {
        await db.Companies.AnyAsync(ct);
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
api.MapAccountAdministration(developmentLogin);
api.MapInvoiceDrafts();
api.MapContacts();
api.MapInvoiceSetup();
api.MapTodo();
api.MapWorkspace();

await app.RunAsync();
