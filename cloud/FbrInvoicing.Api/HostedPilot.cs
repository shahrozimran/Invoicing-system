using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FbrInvoicing.Api;

internal static class HostedPilot
{
    public const string Scheme = "HostedPilot";
    private const int MaximumFailures = 8;
    private static readonly Account UnknownUser = new() { UserId = "Unknown", DisplayName = "Unknown", Role = AccountRole.Viewer };
    private static readonly string UnknownHash = new PasswordHasher<Account>().HashPassword(UnknownUser,
        Convert.ToHexString(RandomNumberGenerator.GetBytes(24)));

    public static string FromDatabaseUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("postgresql" or "postgres")
            || string.IsNullOrWhiteSpace(uri.Host) || uri.AbsolutePath.Length <= 1 || uri.Fragment.Length != 0)
            throw new InvalidOperationException("Provide the PostgreSQL connection URL in HostedPilot__DatabaseUrl.");

        var credentials = uri.UserInfo.Split(':', 2);
        if (credentials.Length != 2 || credentials.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("The PostgreSQL URL requires a login and password.");

        return new NpgsqlConnectionStringBuilder
        {
            Host = uri.IdnHost,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = Uri.UnescapeDataString(uri.AbsolutePath[1..]),
            Username = Uri.UnescapeDataString(credentials[0]),
            Password = Uri.UnescapeDataString(credentials[1]),
            SslMode = SslMode.VerifyFull,
            GssEncryptionMode = GssEncryptionMode.Disable,
            Timeout = 30,
            MaxPoolSize = 8
        }.ConnectionString;
    }

    public static async Task PrepareAsync(IServiceProvider services, IConfiguration configuration)
    {
        var db = services.GetRequiredService<InvoicingDb>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("HostedPilot");
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.OpenConnectionAsync();
                break;
            }
            catch (NpgsqlException ex) when (ex.IsTransient && attempt < 3)
            {
                logger.LogWarning("PostgreSQL connection attempt {Attempt} failed while starting the hosted service.", attempt);
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
            }
        }

        logger.LogInformation("Connected to PostgreSQL. Applying hosted database migrations.");
        await db.Database.MigrateAsync();
        // A separate database prevents publishing any accounts from the installed Windows demo.
        if (await db.Accounts.AnyAsync(x => x.DevelopmentPasswordHash != null))
            throw new InvalidOperationException("Configure a separate PostgreSQL database for the hosted pilot.");

        if (await db.Accounts.AnyAsync(x => x.Role == AccountRole.PlatformAdministrator && x.HostedPasswordHash != null))
            return;

        var userId = AccountEndpoints.NormalizeIdentifier(configuration["HostedPilot:BootstrapUserId"], 48);
        var password = configuration["HostedPilot:BootstrapPassword"];
        if (userId is null)
        {
            logger.LogWarning("Initial administrator setup needs a valid HostedPilot__BootstrapUserId.");
            return;
        }
        if (password is not { Length: >= 20 and <= 128 })
        {
            logger.LogWarning("Initial administrator setup needs HostedPilot__BootstrapPassword to contain 20 to 128 characters.");
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(234875601)");
        if (await db.Accounts.AnyAsync(x => x.Role == AccountRole.PlatformAdministrator))
            return;

        var account = new Account { UserId = userId, DisplayName = "Platform Administrator", Role = AccountRole.PlatformAdministrator };
        var hasher = services.GetRequiredService<IPasswordHasher<Account>>();
        account.HostedPasswordHash = hasher.HashPassword(account, password);
        db.Accounts.Add(account);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        logger.LogInformation("Created the initial hosted platform administrator.");
    }

    public static async Task<IResult> SignIn(AccountEndpoints.SignInRequest input, InvoicingDb db,
        IPasswordHasher<Account> hasher, CancellationToken ct)
    {
        var userId = AccountEndpoints.NormalizeIdentifier(input.UserId, 48);
        if (userId is null || input.Password is not { Length: >= 1 and <= 128 } password)
            return Results.Unauthorized();

        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId && x.IsEnabled, ct);
        var hash = account?.HostedPasswordHash;
        var verified = hasher.VerifyHashedPassword(hash is null ? UnknownUser : account!, hash ?? UnknownHash, password);
        if (account is null || hash is null)
            return Results.Unauthorized();

        var now = DateTimeOffset.UtcNow;
        var available = db.Accounts.Where(x => x.Id == account.Id && x.IsEnabled && x.HostedPasswordHash == hash
            && (x.HostedLockedUntil == null || x.HostedLockedUntil <= now));
        if (verified == PasswordVerificationResult.Failed)
        {
            var until = now.AddMinutes(15);
            await available.ExecuteUpdateAsync(changes => changes
                .SetProperty(x => x.HostedPasswordFailures, x => x.HostedLockedUntil != null ? 1 : x.HostedPasswordFailures + 1)
                .SetProperty(x => x.HostedLockedUntil, x => x.HostedLockedUntil == null && x.HostedPasswordFailures >= MaximumFailures - 1
                    ? until : (DateTimeOffset?)null), ct);
            return Results.Unauthorized();
        }

        var updatedHash = verified == PasswordVerificationResult.SuccessRehashNeeded ? hasher.HashPassword(account, password) : hash;
        var updated = await available.ExecuteUpdateAsync(changes => changes
            .SetProperty(x => x.HostedPasswordFailures, 0)
            .SetProperty(x => x.HostedLockedUntil, (DateTimeOffset?)null)
            .SetProperty(x => x.HostedPasswordHash, updatedHash), ct);
        if (updated != 1)
            return Results.Unauthorized();

        var identity = new ClaimsIdentity([new Claim(IdentityConfiguration.DevelopmentAccountClaim, account.Id.ToString())], Scheme);
        return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: Scheme);
    }
}
