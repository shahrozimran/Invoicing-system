using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace FbrInvoicing.Api;

internal static class InvoiceEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapInvoiceDrafts(this RouteGroupBuilder api)
    {
        var drafts = api.MapGroup("/invoices/drafts");
        drafts.MapGet("", ListDrafts);
        drafts.MapGet("/{id:guid}", GetDraft);
        drafts.MapPost("", CreateDraft);
        drafts.MapPut("/{id:guid}", UpdateDraft);
        drafts.MapPost("/{id:guid}/confirm", ConfirmDraft);
        api.MapGet("/invoices/lookups", ListLookups);
    }

    private static async Task<IResult> ListDrafts(
        int? limit, int? offset, string? q, string? status, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        if (http.GetAccount().CompanyId is not Guid companyId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (limit is < 1 or > 100 || offset is < 0)
            return Results.BadRequest(new { error = "Limit must be 1 to 100 and offset must be nonnegative." });

        var search = DraftLine.Clean(q);
        if (search?.Length > 160 || status is not (null or "Draft" or "Confirmed"))
            return Results.BadRequest(new { error = "Use a search of up to 160 characters and a valid invoice status." });
        var query = CompanyDrafts(db, companyId).AsNoTracking();
        if (status == "Draft")
            query = query.Where(invoice => invoice.ConfirmedAt == null);
        if (status == "Confirmed")
            query = query.Where(invoice => invoice.ConfirmedAt != null);
        if (search is not null)
        {
            var pattern = "%" + search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(invoice => EF.Functions.ILike(invoice.BuyerName, pattern, "\\")
                || (invoice.CustomerReference != null && EF.Functions.ILike(invoice.CustomerReference, pattern, "\\")));
        }

        var pageSize = limit ?? 50;
        var rows = await query
            .OrderByDescending(x => x.UpdatedAt)
            .ThenBy(x => x.Id)
            .Skip(offset ?? 0)
            .Take(pageSize + 1)
            .Select(x => new
            {
                x.Id, x.Revision, x.BuyerName, x.InvoiceDate, x.CustomerReference, x.PreTaxTotal, x.UpdatedAt,
                x.SalesTaxTotal, x.ConfirmedAt
            })
            .ToListAsync(ct);
        return Results.Ok(new
        {
            items = rows.Take(pageSize),
            hasMore = rows.Count > pageSize
        });
    }

    private static async Task<IResult> GetDraft(Guid id, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        if (http.GetAccount().CompanyId is not Guid companyId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var invoice = await FindDraftAsync(db, companyId, id, ct);
        return invoice is null ? Results.NotFound() : Results.Ok(View(invoice));
    }

    private static async Task<IResult> CreateDraft(
        CreateDraftRequest input, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var account = http.GetAccount();
        if (!CanWrite(account) || account.CompanyId is not Guid companyId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (input.RequestId == Guid.Empty)
            return Results.BadRequest(new { error = "A request ID is required. Retain it when retrying a save." });
        if (ValidateDraft(input.Draft) is not { } values)
            return InvalidDraft();

        var content = JsonSerializer.Serialize(values, Json);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        var existing = await FindDraftAsync(db, companyId, input.RequestId, ct);
        if (existing is not null)
            return Replay(existing, fingerprint);

        var now = DatabaseTimestamp();
        var invoice = new InvoiceDraft
        {
            CompanyId = companyId,
            Id = input.RequestId,
            CreationFingerprint = fingerprint,
            BuyerName = values.BuyerName,
            InvoiceDate = values.InvoiceDate,
            CustomerReference = values.CustomerReference,
            LinesJson = JsonSerializer.Serialize(values.Lines, Json),
            DetailsJson = WriteDetails(values.Details),
            PreTaxTotal = values.PreTaxTotal,
            SalesTaxTotal = values.SalesTaxTotal,
            CreatedAt = now,
            UpdatedAt = now,
            CreatedBy = account.Id,
            UpdatedBy = account.Id
        };

        db.InvoiceDrafts.Add(invoice);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (InvoicingDb.UniqueConstraint(exception) == "pk_invoice_draft")
        {
            var concurrent = await FindDraftAsync(db, companyId, input.RequestId, ct);
            return concurrent is null ? Results.Conflict() : Replay(concurrent, fingerprint);
        }
        return Results.Created($"/api/v1/invoices/drafts/{invoice.Id}", View(invoice));
    }

    private static async Task<IResult> UpdateDraft(
        Guid id, UpdateDraftRequest input, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var account = http.GetAccount();
        if (!CanWrite(account) || account.CompanyId is not Guid companyId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (input.ExpectedRevision == Guid.Empty)
            return Results.BadRequest(new { error = "The last received revision is required when updating a draft." });
        if (ValidateDraft(input.Draft) is not { } values)
            return InvalidDraft();

        var invoice = await CompanyDrafts(db, companyId).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (invoice is null)
            return Results.NotFound();
        if (invoice.Revision != input.ExpectedRevision)
            return StaleDraft(invoice.Revision);
        if (invoice.ConfirmedAt is not null)
            return Results.Conflict(new { error = "This confirmed invoice is read-only." });

        invoice.BuyerName = values.BuyerName;
        invoice.InvoiceDate = values.InvoiceDate;
        invoice.CustomerReference = values.CustomerReference;
        invoice.LinesJson = JsonSerializer.Serialize(values.Lines, Json);
        invoice.DetailsJson = WriteDetails(values.Details);
        invoice.PreTaxTotal = values.PreTaxTotal;
        invoice.SalesTaxTotal = values.SalesTaxTotal;
        return await SaveRevisionAsync(invoice, account, db, ct);
    }

    private static async Task<IResult> ConfirmDraft(
        Guid id, ConfirmDraftRequest input, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var account = http.GetAccount();
        if (!CanWrite(account) || account.CompanyId is not Guid companyId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (input.ExpectedRevision == Guid.Empty)
            return Results.BadRequest(new { error = "Reload the saved draft before confirming it." });

        var invoice = await CompanyDrafts(db, companyId).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (invoice is null)
            return Results.NotFound();
        if (invoice.ConfirmedAt is not null)
            return Results.Ok(View(invoice));
        if (invoice.Revision != input.ExpectedRevision)
            return StaleDraft(invoice.Revision);
        if (ReadLines(invoice.LinesJson).Any(line => line.Kind is null
            && (line.HsCode is null || line.SaleType is null || line.Uom is null || line.TaxRate is null)))
        {
            return Results.BadRequest(new { error = "Enter HS code, sale type, UOM and sales tax rate for every product before confirming." });
        }

        invoice.ConfirmedAt = DatabaseTimestamp();
        return await SaveRevisionAsync(invoice, account, db, ct);
    }

    private static async Task<IResult> SaveRevisionAsync(InvoiceDraft invoice, Account account, InvoicingDb db, CancellationToken ct)
    {
        invoice.UpdatedAt = invoice.ConfirmedAt ?? DatabaseTimestamp();
        invoice.UpdatedBy = account.Id;
        invoice.Revision = Guid.NewGuid();

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            var latest = await FindDraftAsync(db, invoice.CompanyId, invoice.Id, ct);
            return latest is null ? Results.NotFound() : StaleDraft(latest.Revision);
        }
        return Results.Ok(View(invoice));
    }

    private static async Task<IResult> ListLookups(HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var account = http.GetAccount();
        if (!CanWrite(account) || account.CompanyId is not Guid companyId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var recent = await CompanyDrafts(db, companyId).AsNoTracking()
            .OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id).Take(100)
            .Select(x => new { x.BuyerName, x.DetailsJson, x.LinesJson }).ToListAsync(ct);
        var customers = recent.Select(row =>
            {
                var details = ReadDetails(row.DetailsJson);
                return new CustomerSuggestion(row.BuyerName, details?.BuyerTaxId, details?.BuyerRegistrationType,
                    details?.BuyerProvince, details?.BuyerAddress);
            })
            .DistinctBy(customer => (customer.Name.ToUpperInvariant(), customer.TaxId?.ToUpperInvariant()))
            .ToArray();
        var products = recent.SelectMany(row => ReadLines(row.LinesJson))
            .Where(line => line.Kind is null)
            .DistinctBy(line => (line.Description.ToUpperInvariant(), line.HsCode, line.SaleType, line.Uom, line.TaxRate))
            .Take(200)
            .ToArray();
        return Results.Ok(new InvoiceLookups(customers, products));
    }

    private static IQueryable<InvoiceDraft> CompanyDrafts(InvoicingDb db, Guid companyId) =>
        db.InvoiceDrafts.Where(x => x.CompanyId == companyId);

    private static Task<InvoiceDraft?> FindDraftAsync(InvoicingDb db, Guid companyId, Guid id, CancellationToken ct) =>
        CompanyDrafts(db, companyId).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);

    private static bool CanWrite(Account account) =>
        account.Role is AccountRole.InvoiceOperator or AccountRole.CompanyAdministrator;

    private static IResult Replay(InvoiceDraft existing, string fingerprint) =>
        existing.CreationFingerprint == fingerprint
            ? Results.Ok(View(existing))
            : Results.Conflict(new { error = "This request ID has already been used for a different draft." });

    private static IResult StaleDraft(Guid currentRevision) =>
        Results.Conflict(new { error = "The draft changed. Reload it and review your edits before saving.", currentRevision });

    private static IResult InvalidDraft() =>
        Results.BadRequest(new { error = "Check the customer, invoice date, reference details and amounts. An invoice needs at least one product and can have up to 100 rows." });

    private static object View(InvoiceDraft invoice) => new
    {
        invoice.Id,
        invoice.CompanyId,
        invoice.Revision,
        invoice.BuyerName,
        invoice.InvoiceDate,
        invoice.CustomerReference,
        invoice.PreTaxTotal,
        invoice.SalesTaxTotal,
        valueIncludingSalesTax = invoice.PreTaxTotal + invoice.SalesTaxTotal,
        invoice.ConfirmedAt,
        currency = "PKR",
        status = invoice.ConfirmedAt is null ? "Draft" : "Confirmed",
        details = ReadDetails(invoice.DetailsJson),
        lines = ReadLines(invoice.LinesJson),
        invoice.CreatedBy,
        invoice.UpdatedBy,
        invoice.CreatedAt,
        invoice.UpdatedAt
    };

    private static DraftValues? ValidateDraft(DraftInput? input)
    {
        var buyer = input?.BuyerName?.Trim();
        var reference = input?.CustomerReference?.Trim();
        if (buyer is null || buyer.Length > 160 || reference?.Length > 100
            || input is null || input.InvoiceDate == default
            || input.Lines is not { Length: >= 1 and <= 100 } lines)
        {
            return null;
        }

        var normalized = new List<DraftLine>(lines.Length);
        foreach (var line in lines)
        {
            if (line?.Normalize() is not { } item)
                return null;
            normalized.Add(item);
        }
        if (normalized.All(line => line.Kind is not null) || !TryNormalizeDetails(input.Details, out var details))
            return null;
        return new DraftValues(buyer, input.InvoiceDate, DraftLine.Clean(reference), normalized,
            normalized.Sum(line => line.ValueExcludingTax), details);
    }

    private static bool TryNormalizeDetails(InvoiceDetails? input, out InvoiceDetails? normalized)
    {
        normalized = null;
        if (input is null)
            return true;

        var details = new InvoiceDetails
        {
            BuyerTaxId = DraftLine.Clean(input.BuyerTaxId),
            BuyerRegistrationType = DraftLine.Clean(input.BuyerRegistrationType),
            BuyerProvince = DraftLine.Clean(input.BuyerProvince),
            BuyerAddress = DraftLine.Clean(input.BuyerAddress),
            PurchaseOrderNumber = DraftLine.Clean(input.PurchaseOrderNumber),
            DeliveryChallan = DraftLine.Clean(input.DeliveryChallan),
            GoodsReceiptNumber = DraftLine.Clean(input.GoodsReceiptNumber),
            Make = DraftLine.Clean(input.Make),
            VehicleNumber = DraftLine.Clean(input.VehicleNumber),
            PaymentTerms = DraftLine.Clean(input.PaymentTerms),
            TermsAndConditions = DraftLine.Clean(input.TermsAndConditions),
            AdvanceTax = input.AdvanceTax
        };
        if (details.BuyerTaxId?.Length > 40 || details.BuyerRegistrationType is not (null or "Registered" or "Unregistered")
            || details.BuyerProvince?.Length > 80 || details.BuyerAddress?.Length > 500
            || details.PurchaseOrderNumber?.Length > 100 || details.DeliveryChallan?.Length > 100
            || details.GoodsReceiptNumber?.Length > 100 || details.Make?.Length > 120
            || details.VehicleNumber?.Length > 40 || details.PaymentTerms?.Length > 160 || details.TermsAndConditions?.Length > 4000
            || details.AdvanceTax is < 0 or > 1_000_000_000_000 || decimal.Round(details.AdvanceTax, 2) != details.AdvanceTax)
            return false;
        normalized = details == new InvoiceDetails() ? null : details;
        return true;
    }

    private static DraftLine[] ReadLines(string json) => JsonSerializer.Deserialize<DraftLine[]>(json, Json) ?? [];
    private static InvoiceDetails? ReadDetails(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<InvoiceDetails>(json, Json);
    private static string? WriteDetails(InvoiceDetails? details) =>
        details is null ? null : JsonSerializer.Serialize(details, Json);

    private static DateTimeOffset DatabaseTimestamp()
    {
        var now = DateTimeOffset.UtcNow;
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    private sealed record CreateDraftRequest(Guid RequestId, DraftInput? Draft);
    private sealed record UpdateDraftRequest(Guid ExpectedRevision, DraftInput? Draft);
    private sealed record ConfirmDraftRequest(Guid ExpectedRevision);
    private sealed record DraftValues(
        string BuyerName, DateOnly InvoiceDate, string? CustomerReference, List<DraftLine> Lines, decimal PreTaxTotal,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] InvoiceDetails? Details)
    {
        [JsonIgnore] public decimal SalesTaxTotal => Lines.Sum(line => line.SalesTax);
    }
}
