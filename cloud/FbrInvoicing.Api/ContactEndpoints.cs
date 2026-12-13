using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace FbrInvoicing.Api;

internal sealed class ContactRecord
{
    public required Guid CompanyId { get; init; }
    public required Guid Id { get; init; }
    public required string CreationFingerprint { get; init; }
    public Guid Revision { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string SearchText { get; set; } = "";
    public string FieldsJson { get; set; } = "";
    public byte[]? Photo { get; set; }
    public bool Archived { get; set; }
    public string? FbrStatlStatus { get; set; }
    public string? FbrStatlStatusCode { get; set; }
}

internal static class ContactEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapContacts(this RouteGroupBuilder api)
    {
        var contacts = api.MapGroup("/contacts");
        contacts.MapGet("", ListAsync);
        contacts.MapGet("/{id:guid}", GetAsync);
        contacts.MapPut("/{id:guid}", SaveAsync).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(5 * 1024 * 1024));
        contacts.MapPost("/{id:guid}/fbr/{kind}", LookupAsync);
    }

    private static async Task<IResult> ListAsync(string? q, bool? archived, string? type, int? offset, int? limit,
        HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        if (http.GetAccount().CompanyId is not Guid companyId)
            return Results.Forbid();

        var search = DraftLine.Clean(q);
        if (search?.Length > 160 || offset is < 0 || limit is < 1 or > 100
            || (type is not null && !ContactOptions.Types.Contains(type)))
            return Error("Use a search of up to 160 characters, a valid contact type and a page size from 1 to 100.");

        var query = db.Contacts.AsNoTracking().Where(row => row.CompanyId == companyId && row.Archived == (archived == true));
        if (type is not null)
            query = query.Where(row => EF.Functions.JsonContains(row.FieldsJson, JsonSerializer.Serialize(new { type }, Json)));
        if (search is not null)
        {
            var pattern = "%" + search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(row => EF.Functions.ILike(row.SearchText, pattern, "\\"));
        }

        var size = limit ?? 48;
        var rows = await query.OrderBy(row => row.Name).ThenBy(row => row.Id)
            .Skip(offset ?? 0).Take(size + 1)
            .Select(row => new { row.Id, row.FieldsJson, row.Archived }).ToListAsync(ct);
        var items = rows.Take(size).Select(row =>
        {
            var fields = ReadFields(row.FieldsJson);
            var address = fields.Address;
            return new ContactSummary(row.Id, fields.Name, fields.Type, fields.BuyerType, address.City, address.State!,
                address.Country, fields.Phone ?? fields.Mobile, fields.Email, fields.TaxId, fields.Tags, row.Archived);
        }).ToArray();
        return Results.Ok(new ContactPage(items, rows.Count > size));
    }

    private static async Task<IResult> GetAsync(Guid id, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        if (http.GetAccount().CompanyId is not Guid companyId)
            return Results.Forbid();
        var row = await db.Contacts.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct);
        return row is null ? Results.NotFound() : Results.Ok(await ViewAsync(row, db, ct));
    }

    private static async Task<IResult> SaveAsync(Guid id, ContactSave input, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        if (!TryWrite(http, out var companyId))
            return Results.Forbid();
        if (id == Guid.Empty || input.Fields is not { } fields)
            return Error("A contact ID and contact details are required.");
        if (Validate(fields, input.Photo) is { } validation)
            return Error(validation);

        fields = fields with { Name = fields.Name.Trim(), Address = fields.Address with { State = fields.Address.State!.Trim() } };
        var json = JsonSerializer.Serialize(fields, Json);
        var row = await db.Contacts.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct);
        if (input.ExpectedRevision == Guid.Empty)
        {
            if (input.Archived)
                return Error("Save the contact before archiving it.");
            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { fields, input.Photo }, Json)));
            if (row is not null)
                return await ReplayAsync(row, fingerprint, db, ct);
            row = new ContactRecord { CompanyId = companyId, Id = id, CreationFingerprint = fingerprint };
            Apply(row, fields, json, input);
            db.Contacts.Add(row);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException exception) when (InvoicingDb.UniqueConstraint(exception) == "pk_contact")
            {
                var concurrent = await db.Contacts.AsNoTracking().SingleAsync(x => x.CompanyId == companyId && x.Id == id, ct);
                return await ReplayAsync(concurrent, fingerprint, db, ct);
            }
            return Results.Created($"/api/v1/contacts/{id}", await ViewAsync(row, db, ct));
        }

        if (row is null)
            return Results.NotFound();
        if (row.Revision != input.ExpectedRevision)
            return Conflict();
        if (!string.Equals(ReadFields(row.FieldsJson).TaxId, fields.TaxId, StringComparison.Ordinal))
        {
            row.FbrStatlStatus = null;
            row.FbrStatlStatusCode = null;
        }
        Apply(row, fields, json, input);
        return await SaveRevisionAsync(row, db, ct);
    }

    private static async Task<IResult> LookupAsync(Guid id, string kind, LookupRequest input, HttpContext http, InvoicingDb db,
        FbrContactLookup lookup, CancellationToken ct)
    {
        if (!TryWrite(http, out var companyId))
            return Results.Forbid();
        if (kind is not ("registration" or "statl"))
            return Results.NotFound();

        var row = await db.Contacts.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct);
        if (row is null)
            return Results.NotFound();
        if (row.Revision != input.ExpectedRevision)
            return Conflict();
        if (row.Archived)
            return Error("Restore this contact before running an FBR lookup.");

        var fields = ReadFields(row.FieldsJson);
        if (fields.TaxId is not { } taxId)
            return Error("Save an NTN or CNIC before running an FBR lookup.");
        var result = await lookup.FetchAsync(companyId, taxId, kind, ct);
        if (result.Error is { } error)
            return Results.Json(new { error }, statusCode: result.HttpStatus);
        if (kind == "registration")
        {
            fields = fields with { BuyerType = result.Value! };
            row.FieldsJson = JsonSerializer.Serialize(fields, Json);
        }
        else
        {
            row.FbrStatlStatus = result.Value;
            row.FbrStatlStatusCode = result.Code;
        }
        return await SaveRevisionAsync(row, db, ct);
    }

    private static string? Validate(ContactFields fields, byte[]? photo)
    {
        if (string.IsNullOrWhiteSpace(fields.Name) || string.IsNullOrWhiteSpace(fields.Address?.State))
            return "Enter the contact name and state or province.";
        if (!ValidLengths(fields) || !ValidLengths(fields.Address))
            return "Check the length of the contact fields.";
        if (!ContactOptions.Types.Contains(fields.Type) || !ContactOptions.BuyerTypes.Contains(fields.BuyerType)
            || (fields.InvoiceSending is not null && !ContactOptions.SendingMethods.Contains(fields.InvoiceSending))
            || (fields.EInvoiceFormat is not null && !ContactOptions.EInvoiceFormats.Contains(fields.EInvoiceFormat))
            || !ContactOptions.AutoPostOptions.Contains(fields.AutoPostBills))
            return "Choose valid contact types and invoicing preferences.";
        if (fields.DiscountPercent is < 0 or > 100 || decimal.Round(fields.DiscountPercent, 4) != fields.DiscountPercent)
            return "Enter a discount from 0 to 100 with up to four decimal places.";
        if (fields.RelatedContacts is null || fields.RelatedContacts.Length > ContactOptions.ChildLimit
            || fields.RelatedContacts.Any(row => row is null || !ContactOptions.AddressTypes.Contains(row.Type)
                || row.Address is null || !ValidLengths(row.Address) || !ValidLengths(row)
                || (row.Type == "Contact" ? DraftLine.Clean(row.Name) is null : row.Address.FullAddress is null)))
            return "Check the related contacts and addresses. A person needs a name and an address entry needs an address.";
        if (fields.BankAccounts is null || fields.BankAccounts.Length > ContactOptions.ChildLimit
            || fields.BankAccounts.Any(row => row is null || !ValidLengths(row) || string.IsNullOrWhiteSpace(row.AccountNumber)))
            return "Check the bank accounts. Each entry needs an account number.";
        if (photo is not null && !ValidPhoto(photo))
            return "Choose a PNG or JPEG photo of up to 256 KB.";
        return null;
    }

    private static bool ValidLengths(object value) => Validator.TryValidateObject(value, new ValidationContext(value), null, true);

    private static bool ValidPhoto(byte[] image) => image.Length is >= 12 and <= ContactOptions.PhotoLimit
        && (image.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            || (image.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) && image.AsSpan().EndsWith(new byte[] { 255, 217 })));

    private static void Apply(ContactRecord row, ContactFields fields, string json, ContactSave input)
    {
        row.Name = fields.Name;
        row.FieldsJson = json;
        row.Photo = input.Photo;
        row.Archived = input.Archived;
        row.SearchText = string.Join("\n", new[] { fields.Name, fields.ParentCompany, fields.Ntn, fields.Cnic, fields.Strn,
            fields.Phone, fields.Mobile, fields.Email, fields.Tags, fields.Address.City, fields.Address.State, fields.Address.Country });
    }

    internal static ContactFields ReadFields(string json) =>
        JsonSerializer.Deserialize<ContactFields>(json, Json) ?? throw new InvalidOperationException("Missing contact details.");

    private static async Task<ContactEntry> ViewAsync(ContactRecord row, InvoicingDb db, CancellationToken ct)
    {
        var invoiced = await db.InvoiceDrafts.AsNoTracking()
            .Where(invoice => invoice.CompanyId == row.CompanyId && invoice.BuyerContactId == row.Id && invoice.Register == "invoices" && !invoice.Archived && invoice.ConfirmedAt != null)
            .GroupBy(invoice => invoice.BuyerContactId)
            .Select(group => new { Count = group.Count(), Amount = group.Sum(invoice => invoice.PreTaxTotal + invoice.SalesTaxTotal) })
            .SingleOrDefaultAsync(ct);
        return new ContactEntry(row.Id, row.Revision, ReadFields(row.FieldsJson), row.Photo, row.Archived,
            row.FbrStatlStatus, row.FbrStatlStatusCode, invoiced?.Count ?? 0, invoiced?.Amount ?? 0);
    }

    private static async Task<IResult> SaveRevisionAsync(ContactRecord row, InvoicingDb db, CancellationToken ct)
    {
        row.Revision = Guid.NewGuid();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict();
        }
        return Results.Ok(await ViewAsync(row, db, ct));
    }

    private static async Task<IResult> ReplayAsync(ContactRecord row, string fingerprint, InvoicingDb db, CancellationToken ct) =>
        row.CreationFingerprint == fingerprint ? Results.Ok(await ViewAsync(row, db, ct))
            : Results.Conflict(new { error = "This contact ID has already been used. Reopen the contact before editing it." });

    private static bool TryWrite(HttpContext http, out Guid companyId)
    {
        var account = http.GetAccount();
        companyId = account.CompanyId.GetValueOrDefault();
        return account.CompanyId.HasValue && account.Role is AccountRole.CompanyAdministrator or AccountRole.InvoiceOperator;
    }

    private static IResult Error(string error) => Results.BadRequest(new { error });
    private static IResult Conflict() =>
        Results.Conflict(new { error = "Someone else changed this contact. Reopen it to see the latest information before saving again." });
    private sealed record LookupRequest(Guid ExpectedRevision);
}
