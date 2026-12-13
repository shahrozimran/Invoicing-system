using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FbrInvoicing.Api;

internal sealed record IdentityConfiguration(string Authority, string Audience, Guid TenantId, string Scope)
{
    public const string DevelopmentScheme = "LocalDevelopment";
    public const string DevelopmentAccountClaim = "local_account_id";

    public static IdentityConfiguration Read(IConfiguration configuration)
    {
        var settings = configuration.GetSection("Entra");
        if (!Uri.TryCreate(settings["Authority"], UriKind.Absolute, out var authority)
            || authority.Scheme != Uri.UriSchemeHttps
            || !Guid.TryParse(settings["TenantId"], out var tenantId)
            || tenantId == Guid.Empty
            || !Guid.TryParse(settings["Audience"], out var audience)
            || audience == Guid.Empty
            || string.IsNullOrWhiteSpace(settings["Scope"]))
        {
            throw new InvalidOperationException("Configure Entra Authority, TenantId, Audience and Scope.");
        }

        return new IdentityConfiguration(authority.AbsoluteUri.TrimEnd('/'), audience.ToString(), tenantId, settings["Scope"]!);
    }
}

internal sealed class AccountFilter(InvoicingDb db) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        var principal = http.User;
        var accounts = db.Accounts.AsNoTracking().Include(x => x.Company).Where(x => x.IsEnabled);
        var local = principal.Identity?.AuthenticationType is IdentityConfiguration.DevelopmentScheme or HostedPilot.Scheme;
        var claim = local ? IdentityConfiguration.DevelopmentAccountClaim : "oid";
        if (!Guid.TryParse(principal.FindFirst(claim)?.Value, out var subject))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var account = local
            ? await accounts.SingleOrDefaultAsync(x => x.Id == subject, http.RequestAborted)
            : await accounts.SingleOrDefaultAsync(x => x.EntraObjectId == subject, http.RequestAborted);
        if (account is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        http.Features.Set(account);
        return await next(invocation);
    }
}

internal static class AccountSetup
{
    public static async Task SeedDevelopmentAsync(IServiceProvider services, string password)
    {
        if (password.Length is < 12 or > 128)
            throw new InvalidOperationException("Use a local test password between 12 and 128 characters.");

        var db = services.GetRequiredService<InvoicingDb>();
        await db.Database.MigrateAsync();

        const string adminId = "DEV-ADMIN";
        const string alphaId = "DEV-ALPHA";
        const string betaId = "DEV-BETA";
        const string reviewerId = "DEV-REVIEWER";
        string[] demoIds = [adminId, alphaId, betaId, reviewerId];
        var present = await db.Accounts.Where(x => demoIds.Contains(x.UserId)).ToListAsync();
        if (present.Count == demoIds.Length && present.All(x => x.DevelopmentPasswordHash is not null && x.EntraObjectId is null))
            return;
        if (present.Count != 0)
            throw new InvalidOperationException("Demo identities conflict with existing accounts. Use a separate development database.");

        var alpha = new Company { Code = "DEMO-ALPHA", Name = "Demo Company Alpha" };
        var beta = new Company { Code = "DEMO-BETA", Name = "Demo Company Beta" };
        Account[] accounts =
        [
            new() { UserId = adminId, DisplayName = "Demo Platform Administrator", Role = AccountRole.PlatformAdministrator },
            new() { UserId = alphaId, DisplayName = "Demo Alpha Operator", CompanyId = alpha.Id, Role = AccountRole.InvoiceOperator },
            new() { UserId = betaId, DisplayName = "Demo Beta Operator", CompanyId = beta.Id, Role = AccountRole.InvoiceOperator },
            new() { UserId = reviewerId, DisplayName = "Demo Alpha Reviewer", CompanyId = alpha.Id, Role = AccountRole.Reviewer }
        ];
        var hasher = services.GetRequiredService<IPasswordHasher<Account>>();
        foreach (var account in accounts)
            account.DevelopmentPasswordHash = hasher.HashPassword(account, password);
        db.Companies.AddRange(alpha, beta);
        db.Accounts.AddRange(accounts);
        await db.SaveChangesAsync();
    }

    public static async Task ProvisionInitialAdministratorAsync(InvoicingDb db, IConfiguration configuration)
    {
        var userId = AccountEndpoints.NormalizeIdentifier(configuration["Entra:InitialAdminUserId"], 48);
        if (userId is null
            || !Guid.TryParse(configuration["Entra:InitialAdminObjectId"], out var objectId)
            || objectId == Guid.Empty)
        {
            throw new InvalidOperationException("Provide Entra__InitialAdminUserId and Entra__InitialAdminObjectId.");
        }

        var existing = await db.Accounts.SingleOrDefaultAsync(x => x.UserId == userId);
        if (existing is { Role: AccountRole.PlatformAdministrator } && existing.EntraObjectId == objectId)
            return;
        if (existing is not null || await db.Accounts.AnyAsync(x => x.EntraObjectId == objectId || x.Role == AccountRole.PlatformAdministrator))
            throw new InvalidOperationException("An administrator or the requested identity already exists.");

        db.Accounts.Add(new Account
        {
            UserId = userId,
            DisplayName = "Platform Administrator",
            EntraObjectId = objectId,
            Role = AccountRole.PlatformAdministrator
        });
        await db.SaveChangesAsync();
    }
}

internal static partial class AccountEndpoints
{
    public static Account GetAccount(this HttpContext http) => http.Features.Get<Account>()!;

    public static object View(Account account) => new
    {
        account.Id,
        account.UserId,
        account.DisplayName,
        account.Role,
        account.IsEnabled,
        company = account.Company is null ? null : new { account.Company.Id, account.Company.Code, account.Company.Name }
    };

    public static async Task<IResult> DevelopmentSignIn(
        SignInRequest input, HttpContext http, InvoicingDb db, IPasswordHasher<Account> hasher, CancellationToken ct)
    {
        var address = http.Connection.RemoteIpAddress;
        if (address is null || !IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address))
            return Results.NotFound();

        var userId = NormalizeIdentifier(input.UserId, 48);
        if (userId is null || string.IsNullOrEmpty(input.Password) || input.Password.Length > 128)
            return Results.Unauthorized();

        var account = await db.Accounts.SingleOrDefaultAsync(x => x.UserId == userId && x.IsEnabled, ct);
        if (account?.DevelopmentPasswordHash is not { } hash
            || hasher.VerifyHashedPassword(account, hash, input.Password) == PasswordVerificationResult.Failed)
        {
            return Results.Unauthorized();
        }

        var identity = new ClaimsIdentity(
            [new Claim(IdentityConfiguration.DevelopmentAccountClaim, account.Id.ToString())],
            IdentityConfiguration.DevelopmentScheme);
        return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: IdentityConfiguration.DevelopmentScheme);
    }

    public static void MapAccountAdministration(this RouteGroupBuilder api, bool developmentLogin, bool hostedPilot)
    {
        api.MapGet("/admin/companies", ListCompanies);
        api.MapPost("/admin/companies", CreateCompany);
        api.MapGet("/admin/accounts", ListAccounts);
        api.MapPost("/admin/accounts", (
            CreateAccountRequest input, HttpContext http, InvoicingDb db, IPasswordHasher<Account> hasher, CancellationToken ct) =>
            CreateAccount(input, http, db, hasher, developmentLogin, hostedPilot, ct));
        api.MapPatch("/admin/accounts/{id:guid}/status", SetAccountStatus);
    }

    private static async Task<IResult> ListCompanies(HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var administrator = http.GetAccount();
        if (administrator.Role is not (AccountRole.PlatformAdministrator or AccountRole.CompanyAdministrator))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var companies = db.Companies.AsNoTracking();
        if (administrator.Role == AccountRole.CompanyAdministrator)
            companies = companies.Where(x => x.Id == administrator.CompanyId);
        return Results.Ok(await companies.OrderBy(x => x.Name).ThenBy(x => x.Code)
            .Select(x => new { x.Id, x.Code, x.Name }).ToListAsync(ct));
    }

    private static async Task<IResult> ListAccounts(Guid companyId, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        if (!CanManageCompany(http.GetAccount(), companyId))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var accounts = await db.Accounts.AsNoTracking().Include(x => x.Company)
            .Where(x => x.CompanyId == companyId).OrderBy(x => x.UserId).ToListAsync(ct);
        return Results.Ok(accounts.Select(View));
    }

    private static async Task<IResult> CreateCompany(CreateCompanyRequest input, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        if (http.GetAccount().Role != AccountRole.PlatformAdministrator)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var code = NormalizeIdentifier(input.Code, 32);
        var name = input.Name?.Trim();
        if (code is null || name is null || name.Length is < 1 or > 160)
            return Results.BadRequest(new { error = "A valid company code and name are required." });

        var company = new Company { Code = code, Name = name };
        db.Companies.Add(company);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (InvoicingDb.UniqueConstraint(exception) == "uq_company_code")
        {
            return Results.Conflict(new { error = "The company code is already in use." });
        }
        return Results.Json(new { company.Id, company.Code, company.Name }, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> CreateAccount(
        CreateAccountRequest input, HttpContext http, InvoicingDb db, IPasswordHasher<Account> hasher,
        bool developmentLogin, bool hostedPilot, CancellationToken ct)
    {
        var administrator = http.GetAccount();
        var companyId = administrator.Role == AccountRole.CompanyAdministrator ? administrator.CompanyId : input.CompanyId;
        if (!CanManageCompany(administrator, input.CompanyId ?? companyId))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var userId = NormalizeIdentifier(input.UserId, 48);
        var displayName = input.DisplayName?.Trim();
        if (userId is null || displayName is null || displayName.Length is < 1 or > 120
            || companyId is null || input.Role is null or AccountRole.PlatformAdministrator
            || input.EntraObjectId == Guid.Empty
            || (input.DevelopmentPassword is not null && (!developmentLogin || input.DevelopmentPassword.Length is < 12 or > 128))
            || (hostedPilot ? input.EntraObjectId is not null || input.Password is not { Length: >= 12 and <= 128 }
                : input.Password is not null || (input.EntraObjectId is null && input.DevelopmentPassword is null)))
        {
            return Results.BadRequest(new { error = "Provide a user ID, display name, company role and valid sign-in identity." });
        }

        var company = await db.Companies.FindAsync([companyId.Value], ct);
        if (company is null)
            return Results.NotFound();

        var account = new Account
        {
            UserId = userId,
            DisplayName = displayName,
            CompanyId = company.Id,
            Company = company,
            Role = input.Role.Value,
            EntraObjectId = input.EntraObjectId
        };
        if (input.DevelopmentPassword is { } demoPassword)
            account.DevelopmentPasswordHash = hasher.HashPassword(account, demoPassword);
        if (input.Password is { } password)
            account.HostedPasswordHash = hasher.HashPassword(account, password);

        db.Accounts.Add(account);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (InvoicingDb.UniqueConstraint(exception) is "uq_account_user_id" or "uq_account_entra_object")
        {
            return Results.Conflict(new { error = "The user ID or sign-in identity is already in use." });
        }
        return Results.Json(View(account), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> SetAccountStatus(
        Guid id, AccountStatusRequest input, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var administrator = http.GetAccount();
        if (administrator.Role is not (AccountRole.CompanyAdministrator or AccountRole.PlatformAdministrator))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (input.IsEnabled is null)
            return Results.BadRequest(new { error = "Provide isEnabled." });

        var query = db.Accounts.Where(x => x.Id == id && x.CompanyId != null);
        if (administrator.Role == AccountRole.CompanyAdministrator)
            query = query.Where(x => x.CompanyId == administrator.CompanyId);
        var account = await query.Include(x => x.Company).SingleOrDefaultAsync(ct);
        if (account is null)
            return Results.NotFound();
        if (account.Id == administrator.Id)
            return Results.BadRequest(new { error = "Ask another administrator to change your account status." });

        account.IsEnabled = input.IsEnabled.Value;
        await db.SaveChangesAsync(ct);
        return Results.Ok(View(account));
    }

    private static bool CanManageCompany(Account administrator, Guid? companyId) =>
        administrator.Role == AccountRole.PlatformAdministrator
        || (administrator.Role == AccountRole.CompanyAdministrator && administrator.CompanyId == companyId);

    public static string? NormalizeIdentifier(string? input, int maximumLength)
    {
        var value = input?.Trim();
        return value is not null && value.Length <= maximumLength && IdentifierPattern().IsMatch(value)
            ? value.ToUpperInvariant()
            : null;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierPattern();

    internal sealed record SignInRequest(string? UserId, string? Password);
    private sealed record CreateCompanyRequest(string? Code, string? Name);
    private sealed record CreateAccountRequest(
        Guid? CompanyId, string? UserId, string? DisplayName, AccountRole? Role, Guid? EntraObjectId, string? DevelopmentPassword, string? Password);
    private sealed record AccountStatusRequest(bool? IsEnabled);
}
