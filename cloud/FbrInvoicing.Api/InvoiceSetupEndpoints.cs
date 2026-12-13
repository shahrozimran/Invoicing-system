using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace FbrInvoicing.Api;

internal sealed class InvoiceSetting
{
    public Guid CompanyId { get; init; }
    public Guid Id { get; init; }
    public Guid Revision { get; set; }
    public required string Kind { get; init; }
    public required string Data { get; set; }
    public Guid? ContactId { get; set; }
    public bool Archived { get; set; }

    public SetupEntry View() => new(Id, Revision, Kind, JsonSerializer.Deserialize<Dictionary<string, string>>(Data)!, Archived, ContactId);
}

internal static class InvoiceSetupEndpoints
{
    public static void MapInvoiceSetup(this RouteGroupBuilder api)
    {
        api.MapGet("/invoices/setup", List);
        api.MapPut("/invoices/setup/{id:guid}", Save);
        api.MapPost("/invoices/references", References);
    }

    private static async Task<IResult> List(HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        if (http.GetAccount().CompanyId is not Guid company)
            return Results.Forbid();
        var rows = await db.InvoiceSettings.AsNoTracking().Where(x => x.CompanyId == company).ToListAsync(ct);
        return Results.Ok(rows.Select(row => row.View()).OrderBy(x => x.Name));
    }

    private static async Task<IResult> Save(Guid id, SetupEntry entry, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var account = http.GetAccount();
        if (account.CompanyId is not Guid company || account.Role is not (AccountRole.InvoiceOperator or AccountRole.CompanyAdministrator))
            return Results.Forbid();
        if (id == Guid.Empty || id != entry.Id)
            return Results.BadRequest();
        if (InvoiceSetup.Validate(entry) is { } error)
            return Results.BadRequest(new { error });
        if (InvoiceSetup.IsPayment(entry.Kind) && !await db.Contacts.AnyAsync(x => x.CompanyId == company
            && x.Id == entry.ContactId && x.Name == entry.Get("Contact") && !x.Archived, ct))
            return Results.BadRequest(new { error = "Choose an active contact from this company." });

        var row = await db.InvoiceSettings.SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == id, ct);
        var data = JsonSerializer.Serialize(entry.Values);
        if (row is null)
        {
            if (entry.Revision != Guid.Empty)
                return Results.NotFound();
            row = new InvoiceSetting { CompanyId = company, Id = id, Kind = entry.Kind, Data = data };
            db.InvoiceSettings.Add(row);
        }
        else if (row.Revision != entry.Revision || row.Kind != entry.Kind)
        {
            var saved = row.View();
            if (saved.Kind == entry.Kind && saved.ContactId == entry.ContactId && saved.Archived == entry.Archived
                && saved.Values.OrderBy(x => x.Key).SequenceEqual(entry.Values.OrderBy(x => x.Key)))
                return Results.Ok(saved);
            return Conflict();
        }
        row.Revision = Guid.NewGuid();
        row.Archived = entry.Archived;
        row.ContactId = InvoiceSetup.IsPayment(entry.Kind) ? entry.ContactId : null;
        row.Data = data;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
        catch (DbUpdateException ex) when (InvoicingDb.UniqueConstraint(ex) == "pk_invoice_setting") { return Conflict(); }
        return Results.Ok(row.View());
    }

    private static IResult Conflict() => Results.Conflict(new { error = "This entry changed. Refresh and reopen it before saving." });

    private static async Task<IResult> References(ReferenceRequest request, HttpContext http, FbrReferences service, CancellationToken ct)
    {
        var account = http.GetAccount();
        if (account.CompanyId is not Guid company || account.Role is not (AccountRole.InvoiceOperator or AccountRole.CompanyAdministrator))
            return Results.Forbid();
        return await service.Fetch(company, request, ct);
    }
}

internal sealed class FbrReferences(HttpClient client, IConfiguration configuration)
{
    public async Task<IResult> Fetch(Guid company, ReferenceRequest input, CancellationToken ct)
    {
        var token = configuration[$"FbrContactLookup:Companies:{company:D}:BearerToken"];
        if (string.IsNullOrWhiteSpace(token))
            return Results.Json(new { error = "Configure the company's FBR token to fetch live references." }, statusCode: 503);
        var date = input.Date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
        var (path, key, label) = input.Kind switch
        {
            "HS codes" => ("v1/itemdesccode", "hS_CODE", "description"),
            "Sale types" => ("v1/transtypecode", "transactioN_TYPE_ID", "transactioN_DESC"),
            "UOM" => ("v1/uom", "uoM_ID", "description"),
            "Countries (FBR province setup)" => ("v1/provinces", "stateProvinceCode", "stateProvinceDesc"),
            "HS units" when input.HsCode is { Length: > 0 and <= 24 } =>
                ($"v2/HS_UOM?hs_code={Uri.EscapeDataString(input.HsCode)}&annexure_id=3", "uoM_ID", "description"),
            "Taxes" when input.Transaction > 0 && input.Province > 0 =>
                ($"v2/SaleTypeToRate?date={date}&transTypeId={input.Transaction}&originationSupplier={input.Province}", "ratE_ID", "ratE_DESC"),
            "SRO codes" when input.Rate > 0 && input.Province > 0 =>
                ($"v1/SroSchedule?rate_id={input.Rate}&date={date}&origination_supplier_csv={input.Province}", "srO_ID", "srO_DESC"),
            "Item serial numbers" when input.Schedule > 0 =>
                ($"v2/SROItem?date={input.Date:yyyy-MM-dd}&sro_id={input.Schedule}", "srO_ITEM_ID", "srO_ITEM_DESC"),
            "Item serial numbers" => ("v1/sroitemcode", "srO_ITEM_ID", "srO_ITEM_DESC"),
            _ => ("", "", "")
        };
        if (path == "" || input.Date == default)
            return Results.BadRequest(new { error = "Check the date, province and reference IDs." });
        using var message = new HttpRequestMessage(HttpMethod.Get, "https://gw.fbr.gov.pk/pdi/" + path);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        try
        {
            using var response = await client.SendAsync(message, ct);
            if (!response.IsSuccessStatusCode)
                return Results.Json(new { error = $"FBR lookup returned HTTP {(int)response.StatusCode}." }, statusCode: 502);
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (body.RootElement.ValueKind != JsonValueKind.Array)
                throw new JsonException();
            var rows = new List<ReferenceItem>();
            foreach (var item in body.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    throw new JsonException();
                string? Read(string field) => DraftLine.Clean(item.EnumerateObject()
                    .FirstOrDefault(p => p.Name.Equals(field, StringComparison.OrdinalIgnoreCase)).Value.ToString());
                if (Read(key) is { } code && Read(label) is { } description)
                    rows.Add(new ReferenceItem(code, description, Read("ratE_VALUE")));
            }
            return Results.Ok(rows);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Results.Json(new { error = "FBR did not return a usable reference list. Try again later." }, statusCode: 502);
        }
    }
}
