using Microsoft.EntityFrameworkCore;

namespace FbrInvoicing.Api;

internal sealed class InvoiceActivity
{
    public Guid CompanyId { get; init; }
    public Guid Id { get; init; }
    public Guid InvoiceId { get; init; }
    public Guid UserId { get; init; }
    public required string Author { get; init; }
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public required string Kind { get; init; }
    public required string Body { get; init; }
    public DateOnly? Due { get; init; }
    public byte[]? File { get; init; }

    public static async Task<IResult> List(Guid id, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var account = http.GetAccount();
        if (account.CompanyId is not Guid company)
            return Results.Forbid();
        if (!await db.InvoiceDrafts.AnyAsync(x => x.CompanyId == company && x.Id == id, ct))
            return Results.NotFound();
        var rows = db.InvoiceActivities.AsNoTracking().Where(x => x.CompanyId == company && x.InvoiceId == id);
        var follows = await rows.Where(x => x.Kind == "Follow" || x.Kind == "Unfollow")
            .OrderByDescending(x => x.Created).Select(x => new { x.UserId, x.Author, x.Kind }).ToArrayAsync(ct);
        var followers = follows.DistinctBy(x => x.UserId).Where(x => x.Kind == "Follow").ToArray();
        var events = await rows.Where(x => x.Kind != "Follow" && x.Kind != "Unfollow").OrderByDescending(x => x.Created)
            .Select(x => new InvoiceEvent(x.Id, x.Kind, x.Body, x.Author, x.Created, x.Due)).ToArrayAsync(ct);
        return Results.Ok(new InvoiceFeed(events, followers.Select(x => x.Author).ToArray(), followers.Any(x => x.UserId == account.Id)));
    }

    public static async Task<IResult> Download(Guid id, Guid key, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        if (http.GetAccount().CompanyId is not Guid company)
            return Results.Forbid();
        var file = await db.InvoiceActivities.Where(x => x.CompanyId == company && x.InvoiceId == id && x.Id == key)
            .Select(x => x.File).SingleOrDefaultAsync(ct);
        return file is null ? Results.NotFound() : Results.Json(file);
    }

    public static async Task<IResult> Post(Guid id, Guid key, InvoiceUpdate input, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var account = http.GetAccount();
        if (account.CompanyId is not Guid company || account.Role is not (AccountRole.InvoiceOperator or AccountRole.CompanyAdministrator))
            return Results.Forbid();
        if (!await db.InvoiceDrafts.AnyAsync(x => x.CompanyId == company && x.Id == id && !x.Archived, ct))
            return Results.NotFound();
        if (key == Guid.Empty || input.Kind is not ("Message" or "Note" or "Activity" or "File" or "Follow" or "Unfollow")
            || DraftLine.Clean(input.Body) is not { Length: <= 4000 } body || (input.Kind == "Activity") != input.Due.HasValue
            || (input.Kind == "File") != (input.File is not null) || input.File is { Length: 0 or > 3145728 }
            || input.Kind == "File" && (body.Length > 160 || body.IndexOfAny(['/', '\\', ':']) >= 0 ||
                Path.GetExtension(body).ToLowerInvariant() is not (".pdf" or ".png" or ".jpg" or ".jpeg")))
            return Results.BadRequest(new { error = "Enter a message, a dated activity, or a PDF or image up to 3 MB." });
        db.InvoiceActivities.Add(new InvoiceActivity
        {
            CompanyId = company, InvoiceId = id, Id = key, Author = account.DisplayName, UserId = account.Id,
            Kind = input.Kind, Body = body, Due = input.Due, File = input.File
        });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (InvoicingDb.UniqueConstraint(ex) == "pk_invoice_activity")
        {
            if (!await db.InvoiceActivities.AnyAsync(x => x.CompanyId == company && x.InvoiceId == id && x.Id == key
                && x.UserId == account.Id && x.Kind == input.Kind && x.Body == body && x.Due == input.Due && x.File == input.File, ct))
                return Results.Conflict();
        }
        return await List(id, http, db, ct);
    }
}
