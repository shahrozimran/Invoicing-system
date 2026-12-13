using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FbrInvoicing.Desktop;

internal static class InvoiceDialogs
{
    public static DraftLine? EditLine(Window owner, DraftLine? existing, SetupEntry[] settings, bool purchase, decimal customerDiscount, string? furtherTax, string? kind = null, bool fromCatalog = false)
    {
        kind = existing?.Kind ?? kind;
        var name = kind ?? "product";
        var (dialog, panel) = AdminDialogs.CreateDialog(owner, $"{(existing is null ? "Add" : "Edit")} {name.ToLowerInvariant()}", kind is null ? 810 : 540);
        var description = AdminDialogs.AddText(panel, owner, kind ?? "Product", 250, existing?.Description);
        DraftLine? result = null;
        if (kind is not null)
        {
            if (kind == DraftLine.Note)
            {
                description.AcceptsReturn = true;
                description.TextWrapping = TextWrapping.Wrap;
                description.Height = 100;
                description.Padding = new Thickness(11, 8, 11, 8);
                description.VerticalContentAlignment = VerticalAlignment.Top;
            }
            AdminDialogs.AddActions(panel, owner, dialog, "Apply", () =>
            {
                result = new DraftLine(description.Text, 0, 0, Kind: kind).Normalize();
                return result is null ? $"Enter the {name.ToLowerInvariant()} text." : null;
            });
        }
        else
        {
            var classification = AddColumns(panel);
            var hsCode = SetupDialog.Choice(owner, SetupDialog.Choices(settings, "HS codes"), existing?.HsCode);
            var uom = SetupDialog.Choice(owner, SetupDialog.Choices(settings, "UOM"), existing?.Uom);
            var saleType = SetupDialog.Choice(owner, SetupDialog.Choices(settings, "Sale types"), existing?.SaleType);
            AdminDialogs.AddField(classification.Left, owner, "HS code", hsCode);
            AdminDialogs.AddField(classification.Right, owner, "UOM", uom);
            AdminDialogs.AddField(panel, owner, "Sale type", saleType);
            hsCode.SelectionChanged += (_, _) =>
            {
                var code = hsCode.SelectedItem as string;
                var mapping = settings.FirstOrDefault(x => !x.Archived && x.Kind == "HS codes" && x.Name == code);
                uom.Text = mapping?.Get("UOM") ?? "";
                hsCode.ToolTip = mapping?.Get("HS code description") ?? SetupView.Description(code ?? "");
            };
            var amounts = AddColumns(panel);
            var quantity = AdminDialogs.AddText(amounts.Left, owner, "FBR quantity", 24, existing?.Quantity.ToString("0.####") ?? "1");
            var price = AdminDialogs.AddText(amounts.Right, owner, "Unit price (PKR)", 24, existing?.UnitPrice.ToString("0.00") ?? "0.00");
            var discount = AdminDialogs.AddText(amounts.Left, owner, "Discount (PKR)", 24, existing?.Discount.ToString("0.00") ?? "0.00");
            var tax = SetupDialog.Choice(owner, FieldForm.Rates(settings, purchase),
                existing?.TaxRate?.ToString("0.####") ?? (existing is null && !purchase ? "18" : ""));
            AdminDialogs.AddField(amounts.Right, owner, "Sales tax rate (%)", tax);
            var options = new Dictionary<string, string>(existing?.Options ?? []);
            if ((existing is null || fromCatalog) && customerDiscount > 0 && !options.ContainsKey("Discount %"))
                options["Discount %"] = customerDiscount.ToString(CultureInfo.InvariantCulture);
            if ((existing is null || fromCatalog) && !string.IsNullOrWhiteSpace(furtherTax) && !options.ContainsKey("Further tax"))
                options["Further tax"] = furtherTax;
            var optionalPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            panel.Children.Add(new Expander { Header = "Additional line fields", Content = optionalPanel,
                IsExpanded = options.Count > 0 });
            var extra = new FieldForm(dialog, optionalPanel, settings, true);
            extra.Add(InvoiceSetup.LineFields, options, "Line");
            saleType.SelectionChanged += (_, _) =>
            {
                if (saleType.SelectedItem is not string name)
                    return;
                var mapping = settings.FirstOrDefault(x => !x.Archived && x.Kind == "Sale types" && x.Name == name);
                var rate = settings.FirstOrDefault(x => !x.Archived && x.Kind == "Taxes" && x.Name == mapping?.Get("FBR taxes"));
                tax.Text = rate?.Get("Percentage") ?? (!purchase && name == "Goods at standard rate (default)" ? "18" : "");
                extra.Set("FBR rate ID", rate?.Get("FBR rate ID") ?? "");
            };
            AdminDialogs.AddActions(panel, owner, dialog, "Apply", () =>
            {
                if (!TryAmount(quantity.Text, out var qty) || qty is <= 0 or > 1_000_000
                    || !TryAmount(price.Text, out var unitPrice) || unitPrice is < 0 or > 1_000_000_000
                    || !TryAmount(discount.Text, out var deduction)
                    || !TryAmount(string.IsNullOrWhiteSpace(tax.Text) ? "0" : tax.Text, out var rate))
                    return "Enter valid numbers for quantity, price, discount and any sales tax rate.";
                var values = extra.Values();
                if (!InvoiceSetup.ValidOptions(values))
                    return "Check the additional fields, amounts and discount percentages.";
                if (values.TryGetValue("Discount %", out var percent))
                {
                    var computed = decimal.Round(decimal.Round(qty * unitPrice, 2, MidpointRounding.AwayFromZero)
                        * decimal.Parse(percent, CultureInfo.InvariantCulture) / 100, 2, MidpointRounding.AwayFromZero);
                    if (deduction != 0 && deduction != computed && deduction != existing?.Discount)
                        return "Use either the discount amount or the percentage in additional fields.";
                    deduction = computed;
                }
                result = new DraftLine(description.Text, qty, unitPrice, deduction, hsCode.Text,
                    saleType.Text, uom.Text, string.IsNullOrWhiteSpace(tax.Text) ? null : rate,
                    Options: values.Count == 0 ? null : values).Normalize();
                return result is null
                    ? "Enter a product and a positive quantity. Check the price, discount and tax rate."
                    : null;
            });
        }

        dialog.Loaded += (_, _) => description.Focus();
        return dialog.ShowDialog() == true ? result : null;
    }

    public static T? Choose<T>(Window owner, string title, string searchLabel, IReadOnlyList<T> choices,
        Func<T, string> label) where T : class
    {
        var (dialog, panel) = AdminDialogs.CreateDialog(owner, title, 560);
        var search = AdminDialogs.AddText(panel, owner, searchLabel, 160);
        var empty = new TextBlock
        {
            Text = choices.Count == 0 ? "No entries available." : "No matching entries.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        panel.Children.Add(empty);
        var list = new ListBox
        {
            Height = 224,
            DisplayMemberPath = nameof(Choice<T>.Label),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent
        };
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 7, 8, 7)));
        list.ItemContainerStyle = itemStyle;
        AutomationProperties.SetName(list, "Search results");
        panel.Children.Add(new Border { Child = list, Style = (Style)owner.FindResource("Card"), Padding = new Thickness(4) });
        var options = choices.Select(value => new Choice<T>(value, label(value))).ToArray();
        search.TextChanged += (_, _) => Filter();
        Filter();
        T? selected = null;
        AdminDialogs.AddActions(panel, owner, dialog, "Use selected", () =>
        {
            selected = (list.SelectedItem as Choice<T>)?.Value;
            return selected is null ? "Select an entry first." : null;
        });
        dialog.Loaded += (_, _) => search.Focus();
        return dialog.ShowDialog() == true ? selected : null;

        void Filter()
        {
            var matches = options.Where(option => option.Label.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            list.ItemsSource = matches;
            empty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public static bool TryAmount(string text, out decimal amount) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out amount)
        || decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);

    private static (StackPanel Left, StackPanel Right) AddColumns(Panel panel)
    {
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var right = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(right, 1);
        columns.Children.Add(left);
        columns.Children.Add(right);
        panel.Children.Add(columns);
        return (left, right);
    }

    private sealed record Choice<T>(T Value, string Label);
}

internal sealed record InvoiceLineRow(int Number, DraftLine Line)
{
    public string? this[string field] => Line.Kind is not null ? null : field switch
    {
        "Tax amount" => Line.SalesTax.ToString("N2"),
        "Total gross amount" => Line.ValueIncludingTax.ToString("N2"),
        _ => Line.Options?.GetValueOrDefault(field)
    };
    public string Product => Line.Kind is null ? Line.Description : $"{Line.Kind} · {Line.Description}";
    public string? Quantity => Line.Kind is null ? Line.Quantity.ToString("0.####") : null;
    public string? UnitPrice => Line.Kind is null ? Line.UnitPrice.ToString("N2") : null;
    public string? Discount => Line.Kind is null ? Line.Discount.ToString("N2") : null;
    public string? Tax => Line.TaxRate?.ToString("0.####") is { } rate ? $"{rate}%" : null;
    public string? Amount => Line.Kind is null ? Line.ValueExcludingTax.ToString("N2") : null;
}
