using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace FbrInvoicing.Api;

internal static class WorkspaceEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapWorkspace(this RouteGroupBuilder api)
    {
        var workspace = api.MapGroup("/workspace");
        workspace.MapGet("/reports/{kind}", Report);
        workspace.MapGet("/messages", Messages);
        workspace.MapPut("/messages/{id:guid}", SendMessage);
    }

    private static async Task<IResult> Report(string kind, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var account = http.GetAccount();
        if (account.CompanyId is not Guid companyId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var invoices = db.InvoiceDrafts.AsNoTracking().Where(x => x.CompanyId == companyId);
        switch (kind)
        {
            case "dashboard":
                var counts = await invoices.GroupBy(x => x.ConfirmedAt != null)
                    .Select(x => new { Confirmed = x.Key, Count = x.Count() }).ToListAsync(ct);
                var tasks = await db.TodoItems.CountAsync(x => x.OwnerId == account.Id && !x.Archived && x.DeletedAt == null
                    && x.Stage != "done" && x.Stage != "cancelled", ct);
                return Results.Ok(new WorkspaceReport(["Work item", "Count"],
                    [["Draft invoices", Count(false)], ["Locally confirmed invoices", Count(true)], ["My open tasks", tasks.ToString()]]));

                string Count(bool confirmed) => (counts.Find(x => x.Confirmed == confirmed)?.Count ?? 0).ToString();
            case "team":
                var people = await db.Accounts.AsNoTracking().Where(x => x.CompanyId == companyId && x.IsEnabled)
                    .OrderBy(x => x.DisplayName).Select(x => new { x.DisplayName, x.Role }).ToListAsync(ct);
                return Results.Ok(new WorkspaceReport(["Name", "Workspace role"],
                    people.Select(x => new[] { x.DisplayName, RoleLabel(x.Role) }).ToArray()));
            case "configuration":
                return Results.Ok(new WorkspaceReport(["Setting", "Value"],
                    [["Invoice type", "Sale invoice"], ["Default currency", "PKR"], ["FBR submission", "Pending integration"]]));
            case "invoice-analysis":
            case "fbr-sales":
                var reportingInvoices = kind == "fbr-sales" ? invoices.Where(x => x.ConfirmedAt != null) : invoices;
                var months = await reportingInvoices.GroupBy(x => new { x.InvoiceDate.Year, x.InvoiceDate.Month })
                    .Select(x => new { x.Key.Year, x.Key.Month, Count = x.Count(), BeforeTax = x.Sum(i => i.PreTaxTotal),
                        Tax = x.Sum(i => i.SalesTaxTotal) }).OrderByDescending(x => x.Year).ThenByDescending(x => x.Month).ToListAsync(ct);
                return Results.Ok(new WorkspaceReport(["Month", "Invoices", "Before tax (PKR)", "Sales tax (PKR)", "Including tax (PKR)"],
                    months.Select(x => new[] { $"{x.Year:D4}-{x.Month:D2}", x.Count.ToString(), Money(x.BeforeTax),
                        Money(x.Tax), Money(x.BeforeTax + x.Tax) }).ToArray()));
            case "fbr-hs":
                var confirmedLines = await invoices.Where(x => x.ConfirmedAt != null).Select(x => x.LinesJson).ToListAsync(ct);
                var codeRows = confirmedLines.SelectMany(ReadLines).Where(x => x.Kind is null)
                    .GroupBy(x => (x.HsCode, x.Uom)).OrderBy(x => x.Key.HsCode).ThenBy(x => x.Key.Uom);
                return Results.Ok(new WorkspaceReport(["HS code", "UOM", "Quantity", "Before tax (PKR)", "Sales tax (PKR)"],
                    codeRows.Select(x => new[] { x.Key.HsCode ?? "Unspecified", x.Key.Uom ?? "—",
                        x.Sum(i => i.Quantity).ToString("0.####", CultureInfo.InvariantCulture), Money(x.Sum(i => i.ValueExcludingTax)),
                        Money(x.Sum(i => i.SalesTax)) }).ToArray()));
            case "contacts":
            case "products":
                var recent = await invoices.OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id).Take(100)
                    .Select(x => new { x.BuyerName, x.DetailsJson, x.LinesJson }).ToListAsync(ct);
                if (kind == "contacts")
                {
                    var customers = recent.Select(x => new { x.BuyerName, Details = x.DetailsJson is null
                        ? null : JsonSerializer.Deserialize<InvoiceDetails>(x.DetailsJson, Json) })
                        .DistinctBy(x => (x.BuyerName.ToUpperInvariant(), x.Details?.BuyerTaxId)).OrderBy(x => x.BuyerName);
                    return Results.Ok(new WorkspaceReport(["Customer", "Tax ID", "Province", "Address"], customers.Select(x =>
                        new[] { x.BuyerName, x.Details?.BuyerTaxId ?? "—", x.Details?.BuyerProvince ?? "—", x.Details?.BuyerAddress ?? "—" }).ToArray()));
                }
                var products = recent.SelectMany(x => ReadLines(x.LinesJson)).Where(x => x.Kind is null)
                    .DistinctBy(x => (x.Description.ToUpperInvariant(), x.HsCode, x.Uom, x.SaleType)).OrderBy(x => x.Description);
                return Results.Ok(new WorkspaceReport(["Product", "HS code", "UOM", "Sale type"], products.Select(x =>
                    new[] { x.Description, x.HsCode ?? "—", x.Uom ?? "—", x.SaleType ?? "—" }).ToArray()));
            default:
                return Results.NotFound();
        }
    }

    private static async Task<IResult> Messages(HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        if (http.GetAccount().CompanyId is not Guid companyId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var messages = await db.CompanyMessages.AsNoTracking().Where(x => x.CompanyId == companyId)
            .OrderByDescending(x => x.SentAt).ThenByDescending(x => x.Id).Take(100)
            .Select(x => new WorkspaceMessage(x.Id, x.Author.DisplayName, x.Body, x.SentAt)).ToListAsync(ct);
        messages.Reverse();
        return Results.Ok(messages);
    }

    private static async Task<IResult> SendMessage(Guid id, MessageBody input, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var account = http.GetAccount();
        if (account.CompanyId is not Guid companyId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var body = DraftLine.Clean(input.Body);
        if (id == Guid.Empty || body is null || body.Length > 2000)
            return Results.BadRequest(new { error = "Enter a message up to 2,000 characters." });

        var existing = await db.CompanyMessages.AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == id, ct);
        if (existing is null)
        {
            var message = new CompanyMessage { CompanyId = companyId, Id = id, AuthorId = account.Id, Body = body, SentAt = DateTimeOffset.UtcNow };
            db.CompanyMessages.Add(message);
            try
            {
                await db.SaveChangesAsync(ct);
                return Results.Ok(new WorkspaceMessage(id, account.DisplayName, body, message.SentAt));
            }
            catch (DbUpdateException exception) when (InvoicingDb.UniqueConstraint(exception) == "pk_company_message")
            {
                existing = await db.CompanyMessages.AsNoTracking().SingleAsync(x => x.CompanyId == companyId && x.Id == id, ct);
            }
        }
        return existing.AuthorId == account.Id && existing.Body == body
            ? Results.Ok(new WorkspaceMessage(id, account.DisplayName, body, existing.SentAt))
            : Results.Conflict(new { error = "That message could not be saved. Please refresh and retry." });
    }

    private static string Money(decimal value) => value.ToString("N2", CultureInfo.InvariantCulture);
    private static DraftLine[] ReadLines(string json) => JsonSerializer.Deserialize<DraftLine[]>(json, Json) ?? [];

    private static string RoleLabel(AccountRole role) => role switch
    {
        AccountRole.CompanyAdministrator => "Company administrator",
        AccountRole.InvoiceOperator => "Invoice operator",
        _ => role.ToString()
    };

    private sealed record MessageBody(string? Body);
}
