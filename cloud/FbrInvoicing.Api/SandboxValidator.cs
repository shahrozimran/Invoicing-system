using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace FbrInvoicing.Api;

internal sealed class SandboxAttempt
{
    public Guid CompanyId { get; init; }
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid InvoiceId { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public required string Scenario { get; init; }
    public required string Request { get; init; }
    public string Status { get; set; } = "Pending";
    public string Response { get; set; } = "";
}

internal sealed class SandboxValidator(HttpClient client, IConfiguration settings)
{
    internal sealed record Check(Guid ExpectedRevision);

    public static async Task<IResult> History(Guid id, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        if (http.GetAccount().CompanyId is not Guid company)
            return Results.Forbid();
        var attempts = db.SandboxAttempts.AsNoTracking().Where(x => x.CompanyId == company && x.InvoiceId == id);
        var latest = await attempts.OrderByDescending(x => x.Created)
            .Select(x => new { x.Status, x.Request, x.Response, Count = attempts.Count() }).FirstOrDefaultAsync(ct);
        return Results.Ok(latest ?? new { Status = "Draft", Request = "", Response = "", Count = 0 });
    }

    public static async Task<IResult> Validate(Guid id, Check check, HttpContext http, InvoicingDb db,
        SandboxValidator validator, CancellationToken ct)
    {
        var account = http.GetAccount();
        if (account.CompanyId is not Guid company || account.Role is not (AccountRole.InvoiceOperator or AccountRole.CompanyAdministrator))
            return Results.Forbid();
        var invoice = await db.InvoiceDrafts.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == id, ct);
        if (invoice is null)
            return Results.NotFound();
        if (invoice.Archived || invoice.Revision != check.ExpectedRevision || invoice.ConfirmedAt is null || invoice.Register != "invoices")
            return Results.Conflict(new { error = "Reload a confirmed sales invoice first." });
        var config = validator.configuration.GetSection($"FbrSandbox:Companies:{company:D}");
        if (new[] { "BearerToken", "Scenario", "SellerId", "SellerName", "Province", "Address" }.Any(k => string.IsNullOrWhiteSpace(config[k])))
            return Results.Json(new { error = "Configure this company’s sandbox token, seller details and scenario on the server first." }, statusCode: 503);

        var details = InvoiceEndpoints.ReadDetails(invoice.DetailsJson);
        var lines = InvoiceEndpoints.ReadLines(invoice.LinesJson).Where(x => x.Kind is null).ToArray();
        if (details?.BuyerProvince is null || details.BuyerAddress is null || details.BuyerRegistrationType is not ("Registered" or "Unregistered")
            || (details.BuyerRegistrationType == "Registered" && details.BuyerTaxId is null) || invoice.BuyerContactId is null)
            return Results.BadRequest(new { error = "This invoice lacks the saved contact’s billing or registration details." });
        if (details.Other?.DocumentType is not (null or "Sale Invoice") || details.AdvanceTax != 0 || lines.Length == 0 ||
            lines.Any(x => x.SaleType != "Goods at standard rate (default)" || x.HsCode is null || x.Uom is null || x.TaxRate is null ||
                x.Options?.Keys.Any(k => k is "Further tax" or "Further tax amount" or "Extra tax" or "Withholding tax" or "Other type tax"
                    or "Exempt" or "FED" or "FED amount" or "Base discount %" or "Trade discount %" or "Trade price" or "Base price") == true))
            return Results.BadRequest(new { error = "Sandbox validation supports standard-rate goods without additional taxes or special pricing." });

        var attempt = new SandboxAttempt
        {
            CompanyId = company, InvoiceId = id, UserId = account.Id, Scenario = config["Scenario"]!,
            Request = JsonSerializer.Serialize(new
            {
                invoiceType = "Sale Invoice", invoiceDate = invoice.InvoiceDate,
                sellerNTNCNIC = config["SellerId"], sellerBusinessName = config["SellerName"],
                sellerProvince = config["Province"], sellerAddress = config["Address"],
                buyerNTNCNIC = details.BuyerTaxId ?? "", buyerBusinessName = invoice.BuyerName,
                buyerProvince = details.BuyerProvince, buyerAddress = details.BuyerAddress,
                buyerRegistrationType = details.BuyerRegistrationType, invoiceRefNo = "", scenarioId = config["Scenario"],
                items = lines.Select(x => new
                {
                    hsCode = x.HsCode, productDescription = x.Description,
                    rate = x.TaxRate!.Value.ToString("0.####", CultureInfo.InvariantCulture) + "%",
                    uoM = x.Uom, quantity = x.Quantity, totalValues = x.ValueIncludingTax,
                    valueSalesExcludingST = x.ValueExcludingTax, fixedNotifiedValueOrRetailPrice = 0,
                    salesTaxApplicable = x.SalesTax, salesTaxWithheldAtSource = 0, extraTax = 0, furtherTax = 0,
                    sroScheduleNo = x.Options?.GetValueOrDefault("SRO") ?? "", fedPayable = 0,
                    discount = x.Discount, saleType = x.SaleType, sroItemSerialNo = x.Options?.GetValueOrDefault("Item serial number") ?? ""
                })
            })
        };
        db.SandboxAttempts.Add(attempt);
        await db.SaveChangesAsync(ct);
        await validator.Send(attempt, config["BearerToken"]!, lines.Length);
        await db.SaveChangesAsync(CancellationToken.None);
        return await History(id, http, db, ct);
    }

    private readonly IConfiguration configuration = settings;

    internal async Task Send(SandboxAttempt attempt, string token, int lineCount)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "https://gw.fbr.gov.pk/di_data/v1/di/validateinvoicedata_sb")
        {
            Content = new StringContent(attempt.Request, Encoding.UTF8, "application/json")
        };
        attempt.Status = "Failed";
        try
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            using var response = await client.SendAsync(message);
            attempt.Response = $"HTTP {(int)response.StatusCode}";
            if (!response.IsSuccessStatusCode)
                return;
            var raw = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(raw);
            var result = doc.RootElement.GetProperty("validationResponse");
            attempt.Response = raw.Replace(token.Trim(), "[redacted]", StringComparison.Ordinal);
            if (result.GetProperty("statusCode").GetString() == "00"
                && string.Equals(result.GetProperty("status").GetString(), "Valid", StringComparison.OrdinalIgnoreCase)
                && result.GetProperty("invoiceStatuses") is var statuses && statuses.GetArrayLength() == lineCount
                && statuses.EnumerateArray().All(item => item.GetProperty("statusCode").GetString() == "00"))
                attempt.Status = "Sandbox valid";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException
            or HttpRequestException or IOException or OperationCanceledException)
        {
            if (!attempt.Response.StartsWith('{'))
                attempt.Response = "No usable sandbox response. Check the sandbox settings and network.";
        }
    }
}
