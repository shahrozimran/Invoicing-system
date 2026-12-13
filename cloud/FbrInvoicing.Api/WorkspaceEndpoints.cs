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

    private static async Task<IResult> Report(string kind, DateOnly? start, DateOnly? end, string? hs, string? brand, string? fbrStatus, bool? detailed,
        HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var account = http.GetAccount();
        if (account.CompanyId is not Guid companyId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var invoices = db.InvoiceDrafts.AsNoTracking().Where(x => x.CompanyId == companyId && !x.Archived && x.Register == "invoices");
        if (start > end || hs?.Length > 100 || brand?.Length > 250 || fbrStatus is not (null or "Draft" or "Sandbox valid" or "Failed" or "Pending"))
            return Results.BadRequest(new { error = "Check report dates, filters and FBR status." });
        if (start.HasValue)
            invoices = invoices.Where(x => x.InvoiceDate >= start.Value);
        if (end.HasValue)
            invoices = invoices.Where(x => x.InvoiceDate <= end.Value);
        var attempts = db.SandboxAttempts.AsNoTracking().Where(t => t.CompanyId == companyId);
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
            case "fbr-logs":
                var history = await attempts.OrderByDescending(t => t.Created).ToListAsync(ct);
                return Results.Ok(new WorkspaceReport(["Number", "Created on (UTC)", "Sandbox status", "Scenario ID", "FBR response"],
                    history.Select(t => new[] { t.InvoiceId.ToString("N")[..12].ToUpperInvariant(), t.Created.ToString("u"),
                        t.Status, t.Scenario, t.Response }).ToArray()));
            case "invoice-analysis":
                var reportingInvoices = invoices;
                var months = await reportingInvoices.GroupBy(x => new { x.InvoiceDate.Year, x.InvoiceDate.Month })
                    .Select(x => new { x.Key.Year, x.Key.Month, Count = x.Count(), BeforeTax = x.Sum(i => i.PreTaxTotal),
                        Tax = x.Sum(i => i.SalesTaxTotal) }).OrderByDescending(x => x.Year).ThenByDescending(x => x.Month).ToListAsync(ct);
                return Results.Ok(new WorkspaceReport(["Month", "Invoices", "Before tax (PKR)", "Sales tax (PKR)", "Including tax (PKR)"],
                    months.Select(x => new[] { $"{x.Year:D4}-{x.Month:D2}", x.Count.ToString(), Money(x.BeforeTax),
                        Money(x.Tax), Money(x.BeforeTax + x.Tax) }).ToArray()));
            case "fbr-sales":
            case "fbr-hs":
                var sales = invoices.Where(i => i.ConfirmedAt != null).OrderByDescending(x => x.InvoiceDate).ThenBy(x => x.Id)
                    .Select(x => new
                    {
                        x.Id, x.InvoiceDate, x.CustomerReference, x.BuyerName, x.DetailsJson, x.LinesJson,
                        Status = attempts.Where(t => t.InvoiceId == x.Id).OrderByDescending(t => t.Created)
                            .Select(t => t.Status).FirstOrDefault() ?? "Draft"
                    });
                if (fbrStatus is not null)
                    sales = sales.Where(x => x.Status == fbrStatus);
                var rows = (await sales.ToListAsync(ct)).SelectMany(x =>
                {
                    var details = InvoiceEndpoints.ReadDetails(x.DetailsJson);
                    return ReadLines(x.LinesJson).Where(l => l.Kind is null
                        && (hs is null || l.HsCode?.Contains(hs, StringComparison.OrdinalIgnoreCase) == true)
                        && (brand is null || l.Options?.GetValueOrDefault("Brand")?.Contains(brand, StringComparison.OrdinalIgnoreCase) == true))
                        .Select(line => (Invoice: x, Details: details, Line: line));
                });
                if (kind == "fbr-sales" || detailed == true)
                    return Results.Ok(new WorkspaceReport(["Invoice date", "Number", "Customer", "NTN / CNIC", "Reference", "PO number",
                        "Product", "Brand", "HS code", "Sale type", "UOM", "Quantity", "Unit price", "Discount", "Before tax",
                        "GST %", "Sales tax", "Including tax", "FBR status"], rows.Select(x => new[]
                        {
                            x.Invoice.InvoiceDate.ToString("yyyy-MM-dd"), x.Invoice.Id.ToString("N")[..12].ToUpperInvariant(),
                            x.Invoice.BuyerName, x.Details?.BuyerTaxId ?? "", x.Invoice.CustomerReference ?? "",
                            x.Details?.PurchaseOrderNumber ?? "", x.Line.Description, x.Line.Options?.GetValueOrDefault("Brand") ?? "",
                            x.Line.HsCode ?? "", x.Line.SaleType ?? "", x.Line.Uom ?? "", x.Line.Quantity.ToString("0.####", CultureInfo.InvariantCulture),
                            Money(x.Line.UnitPrice), Money(x.Line.Discount), Money(x.Line.ValueExcludingTax),
                            x.Line.TaxRate?.ToString("0.####", CultureInfo.InvariantCulture) ?? "", Money(x.Line.SalesTax),
                            Money(x.Line.ValueIncludingTax), x.Invoice.Status
                        }).ToArray()));
                var groups = rows.Select(x => x.Line).GroupBy(x => (x.HsCode, x.Uom)).OrderBy(x => x.Key.HsCode).ThenBy(x => x.Key.Uom);
                return Results.Ok(new WorkspaceReport(["HS code", "UOM", "Quantity", "Before tax", "Sales tax", "Including tax"],
                    groups.Select(x => new[] { x.Key.HsCode ?? "Unspecified", x.Key.Uom ?? "—",
                        x.Sum(i => i.Quantity).ToString("0.####", CultureInfo.InvariantCulture), Money(x.Sum(i => i.ValueExcludingTax)),
                        Money(x.Sum(i => i.SalesTax)), Money(x.Sum(i => i.ValueIncludingTax)) }).ToArray()));
            case "contacts":
                var contacts = await db.Contacts.AsNoTracking().Where(x => x.CompanyId == companyId && !x.Archived)
                    .OrderBy(x => x.Name).Select(x => x.FieldsJson).ToListAsync(ct);
                return Results.Ok(new WorkspaceReport(["Customer", "Tax ID", "Province", "Address"],
                    contacts.Select(ContactEndpoints.ReadFields).Select(x =>
                        new[] { x.Name, x.TaxId ?? "—", x.Address.State ?? "—", x.Address.FullAddress ?? "—" }).ToArray()));
            case "products":
                var products = await db.InvoiceSettings.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && !x.Archived && x.Kind == "Products").ToListAsync(ct);
                return Results.Ok(new WorkspaceReport(["Product", "HS code", "UOM", "Sale type"],
                    products.Select(row => row.View()).Select(x => new[] { x.Name, x.Get("HS code"), x.Get("UOM"), x.Get("Sale type") }).ToArray()));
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
