using System.Text.Json.Serialization;

namespace FbrInvoicing;

internal sealed record DraftInput(string BuyerName, DateOnly InvoiceDate, string? CustomerReference, DraftLine?[] Lines,
    InvoiceDetails? Details = null);

internal sealed record InvoiceDetails
{
    public string? BuyerTaxId { get; init; }
    public string? BuyerRegistrationType { get; init; }
    public string? BuyerProvince { get; init; }
    public string? BuyerAddress { get; init; }
    public string? PurchaseOrderNumber { get; init; }
    public string? DeliveryChallan { get; init; }
    public string? GoodsReceiptNumber { get; init; }
    public string? Make { get; init; }
    public string? VehicleNumber { get; init; }
    public string? PaymentTerms { get; init; }
    public string? TermsAndConditions { get; init; }
    public decimal AdvanceTax { get; init; }
}

internal sealed record DraftLine(
    string Description, decimal Quantity, decimal UnitPrice, decimal Discount = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HsCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SaleType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Uom = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? TaxRate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null)
{
    public const string Section = "Section";
    public const string Note = "Note";

    [JsonIgnore] public decimal ValueExcludingTax => Round(Quantity * UnitPrice) - Discount;
    [JsonIgnore] public decimal SalesTax => Round(ValueExcludingTax * TaxRate.GetValueOrDefault() / 100);
    [JsonIgnore] public decimal ValueIncludingTax => ValueExcludingTax + SalesTax;

    public DraftLine? Normalize()
    {
        var description = Clean(Description);
        if (description is null || description.Length > 250)
            return null;
        if (Kind is Section or Note)
            return new DraftLine(description, 0, 0, Kind: Kind);
        if (Kind is not null || Quantity is <= 0 or > 1_000_000 || decimal.Round(Quantity, 4) != Quantity
            || UnitPrice is < 0 or > 1_000_000_000 || decimal.Round(UnitPrice, 2) != UnitPrice
            || Discount < 0 || decimal.Round(Discount, 2) != Discount
            || TaxRate is < 0 or > 100 || (TaxRate is decimal tax && decimal.Round(tax, 4) != tax))
            return null;
        var hsCode = Clean(HsCode);
        var saleType = Clean(SaleType);
        var uom = Clean(Uom);
        if (hsCode?.Length > 24 || saleType?.Length > 160 || uom?.Length > 80 || ValueExcludingTax < 0)
            return null;
        return this with { Description = description, HsCode = hsCode, SaleType = saleType, Uom = uom };
    }

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static decimal Round(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
}

internal sealed record CustomerSuggestion(string Name, string? TaxId, string? RegistrationType, string? Province, string? Address)
{
    [JsonIgnore] public string Label => TaxId is null ? Name : $"{Name} · {TaxId}";
}

internal sealed record InvoiceLookups(CustomerSuggestion[] Customers, DraftLine[] Products);
