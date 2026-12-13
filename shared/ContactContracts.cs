using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace FbrInvoicing;

internal static class ContactOptions
{
    public static readonly string[] Types = ["Individual", "Company"];
    public static readonly string[] BuyerTypes = ["Unregistered", "Registered", "Unregistered Distributor", "Retail Consumer"];
    public static readonly string[] AddressTypes = ["Contact", "Invoice Address", "Delivery Address", "Other Address", "Private Address"];
    public static readonly string[] SendingMethods = ["Download", "by Email", "by Post"];
    public static readonly string[] EInvoiceFormats =
    [
        "XML format", "France (FacturX)", "EU Standard (Peppol Bis 3.0)", "Germany (XRechnung)",
        "Netherlands (NLCIUS)", "Australia (BIS Billing 3.0 A-NZ)", "Singapore (BIS Billing 3.0 SG)"
    ];
    public const string DefaultAutoPost = "Ask after 3 validations without edits";
    public static readonly string[] AutoPostOptions = [DefaultAutoPost, "Always", "Never"];
    public const int PhotoLimit = 256 * 1024;
    public const int ChildLimit = 50;
}

internal sealed record ContactAddress(
    [property: StringLength(160)] string? Street = null,
    [property: StringLength(160)] string? Street2 = null,
    [property: StringLength(80)] string? City = null,
    [property: StringLength(80)] string? State = null,
    [property: StringLength(24)] string? Zip = null,
    [property: StringLength(80)] string? Country = null)
{
    [JsonIgnore] public string? FullAddress => DraftLine.Clean(string.Join(", ", new[] { Street, Street2, City, State, Zip, Country }
        .Select(DraftLine.Clean).OfType<string>()));
}

internal sealed record RelatedContact(
    string Type,
    [property: StringLength(160)] string? Name,
    [property: StringLength(80)] string? Title,
    [property: StringLength(100)] string? JobPosition,
    [property: StringLength(40)] string? Phone,
    [property: StringLength(40)] string? Mobile,
    [property: StringLength(160)] string? Email,
    ContactAddress Address,
    [property: StringLength(4000)] string? Notes)
{
    [JsonIgnore] public string Label => DraftLine.Clean(Name) ?? Address.FullAddress ?? Type;
}

internal sealed record ContactBankAccount(
    [property: Required, StringLength(80)] string AccountNumber,
    [property: StringLength(160)] string? Bank,
    bool SendMoney);

internal sealed record ContactFields
{
    [Required, StringLength(160)] public string Name { get; init; } = "";
    public string Type { get; init; } = "Company";
    [StringLength(160)] public string? ParentCompany { get; init; }
    [StringLength(80)] public string? Title { get; init; }
    [StringLength(100)] public string? JobPosition { get; init; }
    public ContactAddress Address { get; init; } = new(Country: "Pakistan");
    [StringLength(40)] public string? Phone { get; init; }
    [StringLength(40)] public string? Mobile { get; init; }
    [StringLength(160)] public string? Email { get; init; }
    [StringLength(250)] public string? Website { get; init; }
    [StringLength(250)] public string? Tags { get; init; }
    [StringLength(40)] public string? Ntn { get; init; }
    public string BuyerType { get; init; } = "Unregistered";
    [StringLength(40)] public string? Cnic { get; init; }
    [StringLength(40)] public string? Strn { get; init; }
    [StringLength(100)] public string? AdvanceTax { get; init; }
    [StringLength(100)] public string? FurtherTax { get; init; }
    public decimal DiscountPercent { get; init; }
    [StringLength(4000)] public string? TermsAndConditions { get; init; }
    public RelatedContact[] RelatedContacts { get; init; } = [];
    [StringLength(160)] public string? Salesperson { get; init; }
    [StringLength(160)] public string? SalesPaymentTerms { get; init; }
    [StringLength(160)] public string? SalesPaymentMethod { get; init; }
    [StringLength(160)] public string? SalesPricelist { get; init; } = "Default (PKR)";
    [StringLength(160)] public string? PurchasePaymentTerms { get; init; }
    [StringLength(160)] public string? PurchasePaymentMethod { get; init; }
    [StringLength(160)] public string? FiscalPosition { get; init; }
    [StringLength(80)] public string? CompanyIdentifier { get; init; }
    [StringLength(100)] public string? Reference { get; init; }
    [StringLength(160)] public string? Industry { get; init; }
    public ContactBankAccount[] BankAccounts { get; init; } = [];
    public string? InvoiceSending { get; init; }
    public string? EInvoiceFormat { get; init; }
    [StringLength(160)] public string? PeppolIdScheme { get; init; }
    [StringLength(160)] public string? EInvoiceEndpointId { get; init; }
    public string AutoPostBills { get; init; } = ContactOptions.DefaultAutoPost;
    [StringLength(10000)] public string? InternalNotes { get; init; }

    [JsonIgnore] public string? TaxId => DraftLine.Clean(Ntn) is { } ntn && ntn != "/" ? ntn : DraftLine.Clean(Cnic);
}

internal sealed record ContactSave(Guid ExpectedRevision, ContactFields? Fields, byte[]? Photo = null, bool Archived = false);
internal sealed record ContactEntry(Guid Id, Guid Revision, ContactFields Fields, byte[]? Photo, bool Archived,
    string? FbrStatlStatus, string? FbrStatlStatusCode, int InvoicedCount, decimal InvoicedAmount);

internal sealed record ContactSummary(Guid Id, string Name, string Type, string BuyerType, string? City, string State,
    string? Country, string? Phone, string? Email, string? TaxId, string? Tags, bool Archived)
{
    [JsonIgnore] public string Location => string.Join(", ", new[] { City, State, Country }.Where(value => !string.IsNullOrWhiteSpace(value)));
    [JsonIgnore] public string Initials => string.Concat(Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2)
        .Select(word => System.Globalization.StringInfo.GetNextTextElement(word).ToUpperInvariant()));
}

internal sealed record ContactPage(ContactSummary[] Items, bool HasMore);
