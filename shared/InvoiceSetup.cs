using System.Globalization;
using System.Text.Json.Serialization;

namespace FbrInvoicing;

internal sealed record InvoiceInfo
{
    public string DocumentType { get; init; } = "Sale Invoice";
    public string Register { get; init; } = "invoices";
    public string? CustomerReference { get; init; }
    public string? Salesperson { get; init; }
    public string? RecipientBank { get; init; }
    public string? PaymentReference { get; init; }
    public DateOnly? DeliveryDate { get; init; }
    public DateOnly? DueDate { get; init; }
    public string? Incoterm { get; init; }
    public string? IncotermLocation { get; init; }
    public string? FiscalPosition { get; init; }
    public string? PaymentMethod { get; init; }
    public string AutoPost { get; init; } = "No";
    public bool Checked { get; init; }
    public string? AdvanceTaxName { get; init; }
    public string? BillReference { get; init; }
    public DateOnly? AccountingDate { get; init; }

    public bool Valid() => InvoiceSetup.Types.Contains(DocumentType) && InvoiceSetup.AutoPost.Contains(AutoPost)
        && Register is "invoices" or "credits" or "bills" or "refunds"
        && (Register != "credits" || DocumentType == "Credit Note")
        && (Register != "invoices" || DocumentType != "Credit Note")
        && new[] { CustomerReference, Salesperson, RecipientBank, PaymentReference, Incoterm, IncotermLocation,
            FiscalPosition, PaymentMethod, AdvanceTaxName, BillReference }.All(x => x is null or { Length: <= 250 });
}

internal sealed record SetupEntry(Guid Id, Guid Revision, string Kind, Dictionary<string, string> Values,
    bool Archived = false, Guid? ContactId = null)
{
    [JsonIgnore] public string Name => Get(InvoiceSetup.Fields[Kind][0]);
    public string Get(string field) => Values.GetValueOrDefault(field, "");
    public decimal Number(string field) => decimal.TryParse(Get(field), NumberStyles.AllowDecimalPoint |
        NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : 0;

    public DraftLine Product(bool purchase)
    {
        var options = Values.Where(pair => InvoiceSetup.LineFields.Contains(pair.Key)).ToDictionary();
        var price = Number(purchase ? "Cost" : "FBR price");
        var tax = Get(purchase ? "Purchase taxes" : "Sales taxes");
        return new DraftLine(Name, 1, price, 0, Get("HS code"), Get("Sale type"), Get("UOM"),
            tax == "" ? null : Number(purchase ? "Purchase taxes" : "Sales taxes"), Options: options).Normalize()!;
    }
}

internal sealed record ReferenceItem(string Code, string Label, string? Rate);
internal sealed record ReferenceRequest(string Kind, DateOnly Date, int? Province = null, int? Transaction = null,
    int? Rate = null, int? Schedule = null, string? HsCode = null);

internal static class InvoiceSetup
{
    public static readonly string[] Types = ["Sale Invoice", "Debit Note", "Credit Note", "Sales tax with holding (STWH)"];
    public static readonly string[] AutoPost = ["No", "At Date", "Monthly", "Quarterly", "Yearly"];
    public static readonly string[] Terms = ["Immediate Payment", "15 Days", "21 Days", "30 Days", "45 Days",
        "End of Following Month", "10 Days after End of Next Month", "30% Now, Balance 60 Days", "2/7 Net 30", "90 days, on the 10th"];
    public static readonly string[] Units = ["Unit", "MT", "Bill of lading", "SET", "NO", "1000 kWh", "KWH", "40KG",
        "Liter", "SqY", "Bag", "KG", "MMBTU", "Meter", "Carat", "Cubic Metre", "Dozen", "Gram", "Gallon", "Kilogram",
        "Pound", "Timber Logs", "Packs", "Pair", "Square Foot", "Square Metre", "Thousand Unit", "Mega Watt", "Foot",
        "Barrels", "Numbers, pieces, units"];
    public static readonly string[] SaleTypes = ["Services", "Goods at standard rate (default)", "Goods at Reduced Rate",
        "Goods at zero-rate", "Petroleum Products", "Electricity Supply to Retailers", "SIM", "Gas to CNG stations",
        "Mobile Phones", "Rerollable scrap by ship breakers", "Processing/Conversion of Goods", "3rd Schedule Goods",
        "Goods (FED in ST Mode)", "Services (FED in ST Mode)", "Exempt goods", "DTRE goods", "Cotton ginners",
        "Electric Vehicle", "Cement /Concrete Block", "Telecommunication services", "Steel melting and re-rolling",
        "Ship breaking", "Potassium Chlorate", "Non-Adjustable Supplies", "Goods as per SRO.297(I)/2023", "CNG Sales", "Toll Manufacturing"];
    public static readonly string[] Rates = ["18", "4", "0", "1", "2", "3", "5", "8", "10", "13", "15", "16", "17", "19.5"];
    public static readonly string[] LineFields = ["Article no", "PO number", "Item serial number", "SRO", "Packing",
        "Packing qty", "Packing price", "Color", "Battery", "Vehicle identification number", "Motor number", "Brand",
        "Label", "Account", "Further tax", "Further tax amount", "Trade price", "Trade discount %", "Base discount %",
        "Base price", "FED", "FED amount", "Extra tax", "Withholding tax", "Other type tax", "Exempt", "Discount %", "FBR rate ID"];
    public static readonly string[] PaymentFields = ["Number", "Date", "Contact", "Amount", "Journal", "Payment method",
        "Payment type", "Memo", "Company bank account", "State", "Currency"];
    public static readonly Dictionary<string, string[]> Fields = new()
    {
        ["Products"] = ["Name", "Reference", "HS code", "UOM", "Sale type", "FBR price", "Sales taxes", "Purchase taxes",
            "SRO", "Item serial number", "Product type", "Sales", "Purchase", "Category", "Brand", "Cost", "HS code description",
            "Packing", "Weight", "Packing price", "Base discount %", "Base price", "Discount %", "Trade price", "Trade discount %",
            "Color", "Battery", "FED", "Further tax", "Extra tax", "Withholding tax", "Other type tax", "Exempt",
            "Freight charges", "Barcode", "Internal notes", "FBR rate ID"],
        ["Payment terms"] = ["Payment terms", "Days"],
        ["Bank accounts"] = ["Account number", "Bank", "Account holder", "Journal"],
        ["Taxes"] = ["Tax name", "Percentage", "Tax type", "FBR rate ID", "Tax scope", "Label on invoices", "Description"],
        ["Journals"] = ["Journal name", "Type", "Short code", "Default account"],
        ["Currencies"] = ["Currency", "Symbol", "Name", "Last update", "Unit per PKR"],
        ["Fiscal positions"] = ["Fiscal position", "Description"],
        ["Payment methods"] = ["Payment method", "Journal", "Description"],
        ["Product categories"] = ["Category", "Parent category"],
        ["Item serial numbers"] = ["Item serial number", "FBR SRO item ID", "SRO"],
        ["SRO codes"] = ["SRO", "FBR SRO ID", "FBR rate ID"],
        ["HS codes"] = ["HS code", "HS code description", "UOM", "All FBR UOMs", "FBR fetch status"],
        ["Sale types"] = ["Sale type", "FBR transaction type ID", "FBR taxes"],
        ["UOM"] = ["UOM", "FBR unit ID"],
        ["Packing"] = ["Packing"],
        ["Countries (FBR province setup)"] = ["Country name", "Country code", "Province", "FBR province ID"],
        ["Advance taxes"] = ["Tax name", "Percentage"],
        ["Customer payments"] = PaymentFields,
        ["Vendor payments"] = PaymentFields
    };

    public static bool IsPayment(string kind) => kind is "Customer payments" or "Vendor payments";
    public static bool Numeric(string field) => field is "FBR price" or "Sales taxes" or "Purchase taxes" or "Percentage"
        or "Cost" or "Packing qty" or "Packing price" or "Weight" or "Base price" or "Trade price" or "Amount"
        or "Days" or "Unit per PKR" or "Further tax amount" or "FED amount" || field.EndsWith(" %");

    private static bool ValidField(string field, string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > (field is "Internal notes" or "HS code description" ? 4000 : 250))
            return false;
        if (!Numeric(field))
            return true;
        if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
                out var number) || number is < 0 or > 1_000_000_000 || decimal.Round(number, 4) != number)
            return false;
        return field switch
        {
            "Amount" => number > 0 && decimal.Round(number, 2) == number,
            "Cost" or "FBR price" => decimal.Round(number, 2) == number,
            "Sales taxes" or "Purchase taxes" or "Percentage" => number <= 100,
            "Days" => number <= 3650 && number == decimal.Truncate(number),
            _ => !field.EndsWith(" %") || number <= 100
        };
    }

    public static bool ValidOptions(Dictionary<string, string>? options) =>
        options is null || options.All(pair => LineFields.Contains(pair.Key) && ValidField(pair.Key, pair.Value));

    public static string? Validate(SetupEntry entry)
    {
        if (entry.Kind is null || !Fields.TryGetValue(entry.Kind, out var fields) || entry.Values is null
            || string.IsNullOrWhiteSpace(entry.Name))
            return "Enter the first field and choose a valid register.";
        foreach (var pair in entry.Values)
            if (!fields.Contains(pair.Key) || !ValidField(pair.Key, pair.Value))
                return $"Check {pair.Key}. Use valid amounts and percentages.";
        if (entry.Kind == "Products" && (entry.Get("FBR price") == "" || entry.Get("HS code").Length > 24
            || entry.Get("Sale type").Length > 160 || entry.Get("UOM").Length > 80))
            return "Enter the FBR price and check the product classification.";
        if (entry.Kind is "Taxes" or "Advance taxes" && entry.Get("Percentage") == "")
            return "Enter the tax percentage.";
        if (IsPayment(entry.Kind) && (entry.ContactId is null || entry.Get("Amount") == "" ||
            !DateOnly.TryParseExact(entry.Get("Date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || entry.Get("Currency") != "PKR" || entry.Get("State") is not ("Draft" or "Recorded" or "Cancelled")))
            return "Choose a contact, date, amount and payment state in PKR.";
        return null;
    }
}
