using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FbrInvoicing.Desktop;

internal static class InvoiceDialogs
{
    public static DraftLine? EditLine(Window owner, DraftLine? existing, string? kind = null)
    {
        kind = existing?.Kind ?? kind;
        var name = kind ?? "product";
        var (dialog, panel) = AdminDialogs.CreateDialog(owner, $"{(existing is null ? "Add" : "Edit")} {name.ToLowerInvariant()}", 540);
        var description = AdminDialogs.AddText(panel, owner, kind ?? "Product or description", 250, existing?.Description);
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
            var hsCode = AdminDialogs.AddText(classification.Left, owner, "HS code", 24, existing?.HsCode);
            var uom = AdminDialogs.AddText(classification.Right, owner, "UOM", 80, existing?.Uom);
            var saleType = AdminDialogs.AddText(panel, owner, "Sale type", 160, existing?.SaleType);
            var amounts = AddColumns(panel);
            var quantity = AdminDialogs.AddText(amounts.Left, owner, "FBR quantity", 24, existing?.Quantity.ToString("0.####") ?? "1");
            var price = AdminDialogs.AddText(amounts.Right, owner, "Unit price (PKR)", 24, existing?.UnitPrice.ToString("0.00") ?? "0.00");
            var discount = AdminDialogs.AddText(amounts.Left, owner, "Discount (PKR)", 24, existing?.Discount.ToString("0.00") ?? "0.00");
            var tax = AdminDialogs.AddText(amounts.Right, owner, "Sales tax rate (%)", 16, existing?.TaxRate?.ToString("0.####"));
            AdminDialogs.AddActions(panel, owner, dialog, "Apply", () =>
            {
                if (!TryAmount(quantity.Text, out var qty) || !TryAmount(price.Text, out var unitPrice)
                    || !TryAmount(discount.Text, out var deduction)
                    || !TryAmount(string.IsNullOrWhiteSpace(tax.Text) ? "0" : tax.Text, out var rate))
                    return "Enter valid numbers for quantity, price, discount and any sales tax rate.";
                result = new DraftLine(description.Text, qty, unitPrice, deduction, hsCode.Text,
                    saleType.Text, uom.Text, string.IsNullOrWhiteSpace(tax.Text) ? null : rate).Normalize();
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
            Text = choices.Count == 0 ? "No entries from recently saved invoices." : "No matching entries.",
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
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out amount);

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
    public string Product => Line.Kind is null ? Line.Description : $"{Line.Kind} · {Line.Description}";
    public string? Quantity => Line.Kind is null ? Line.Quantity.ToString("0.####") : null;
    public string? UnitPrice => Line.Kind is null ? Line.UnitPrice.ToString("N2") : null;
    public string? Discount => Line.Kind is null ? Line.Discount.ToString("N2") : null;
    public string? Tax => Line.TaxRate?.ToString("0.####") is { } rate ? $"{rate}%" : null;
    public string? Amount => Line.Kind is null ? Line.ValueExcludingTax.ToString("N2") : null;
}
