using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace FbrInvoicing.Desktop;

internal static class SetupDialog
{
    public static IEnumerable<string> Choices(IEnumerable<SetupEntry> settings, string kind) =>
        settings.Where(x => !x.Archived && x.Kind == kind).Select(x => x.Name)
            .Concat(SetupView.Defaults(kind)).Distinct(StringComparer.OrdinalIgnoreCase);

    public static ComboBox Choice(Window owner, IEnumerable<string> items, string? value, bool editable = true)
    {
        var choices = items.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!string.IsNullOrWhiteSpace(value) && !choices.Contains(value))
            choices.Insert(0, value);
        var box = new ComboBox { IsEditable = editable, ItemsSource = choices, MinHeight = 40, MaxDropDownHeight = 260,
            VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(9, 4, 9, 4) };
        VirtualizingPanel.SetIsVirtualizing(box, true);
        if (editable)
            box.Text = value ?? "";
        else
        {
            box.Style = (Style)owner.FindResource("Select");
            box.SelectedItem = value;
        }
        return box;
    }

    public static bool Edit(Window owner, InvoicingApi api, string kind, SetupEntry? entry, SetupEntry[] settings, bool write)
    {
        var isNew = entry is null || entry.Id == Guid.Empty;
        var id = isNew ? Guid.NewGuid() : entry!.Id;
        var contactId = entry?.ContactId;
        var (dialog, panel) = AdminDialogs.CreateDialog(owner, kind, 810);
        var values = entry?.Values ?? new Dictionary<string, string>();
        if (entry is null && kind == "Products")
            values = new() { ["Product type"] = "Goods", ["FBR price"] = "1.00", ["Cost"] = "0.00",
                ["Sales taxes"] = "18", ["Sales"] = "Yes", ["Purchase"] = "Yes", ["Category"] = "All" };
        if (entry is null && InvoiceSetup.IsPayment(kind))
            values = new() { ["Date"] = DateTime.Today.ToString("yyyy-MM-dd"), ["Journal"] = "Bank", ["State"] = "Draft",
                ["Payment type"] = kind == "Customer payments" ? "Receive" : "Send", ["Currency"] = "PKR",
                ["Number"] = "PAY-" + id.ToString("N")[..10].ToUpperInvariant(), ["Payment method"] = "Manual Payment" };
        var form = new FieldForm(dialog, panel, settings, write);
        form.Add(InvoiceSetup.Fields[kind], values, kind);
        if (InvoiceSetup.IsPayment(kind) && write)
        {
            var choose = new Button { Content = "Select contact", Style = (Style)owner.FindResource("Quiet") };
            panel.Children.Insert(1, choose);
            choose.Click += async (_, _) =>
            {
                try
                {
                    if (await ContactPicker.ChooseAsync(dialog, api, kind == "Vendor payments") is { } customer)
                    {
                        contactId = customer.ContactId;
                        form.Set("Contact", customer.Name);
                    }
                }
                catch (Exception ex) when (MainWindow.IsConnectionOrApiError(ex)) { MessageBox.Show(dialog, MainWindow.Explain(ex)); }
            };
        }
        if (write && kind is "HS codes" or "Products")
        {
            var units = new Button { Content = "Fetch units for HS code from FBR", Style = (Style)owner.FindResource("Quiet") };
            panel.Children.Add(units);
            units.Click += async (_, _) =>
            {
                units.IsEnabled = false;
                try
                {
                    var code = form.Read("HS code");
                    if (string.IsNullOrWhiteSpace(code))
                    {
                        MessageBox.Show(dialog, "Choose an HS code first.");
                        return;
                    }
                    var result = await api.ReferencesAsync(new ReferenceRequest("HS units", DateOnly.FromDateTime(DateTime.Today), HsCode: code));
                    if (!dialog.IsVisible || code != form.Read("HS code"))
                        return;
                    if (InvoiceDialogs.Choose(dialog, "FBR units", "Search units", result, row => row.Label) is { } unit)
                    {
                        form.Set("UOM", unit.Label);
                        if (kind == "HS codes")
                        {
                            form.Set("All FBR UOMs", string.Join(", ", result.Select(x => x.Label)));
                            form.Set("FBR fetch status", "Done");
                        }
                    }
                }
                catch (Exception ex) when (MainWindow.IsConnectionOrApiError(ex))
                {
                    if (dialog.IsVisible)
                        MessageBox.Show(dialog, MainWindow.Explain(ex));
                }
                finally { units.IsEnabled = true; }
            };
        }
        if (!write)
        {
            panel.Children.Add(new Button { Content = "Close", IsCancel = true, Style = (Style)owner.FindResource("Secondary") });
            dialog.ShowDialog();
            return false;
        }
        AdminDialogs.AddAsyncActions(panel, owner, dialog, "Save", async () =>
        {
            var input = new SetupEntry(id, entry?.Revision ?? Guid.Empty, kind, form.Values(), entry?.Archived ?? false, contactId);
            if (InvoiceSetup.Validate(input) is { } error)
                return error;
            try { await api.SaveSettingAsync(input); }
            catch (Exception ex) when (MainWindow.IsConnectionOrApiError(ex)) { return MainWindow.Explain(ex); }
            return null;
        });
        return dialog.ShowDialog() == true;
    }
}

internal sealed class FieldForm(Window owner, StackPanel parent, SetupEntry[] settings, bool write)
{
    private readonly Dictionary<string, Control> _controls = [];
    public void Add(IEnumerable<string> fields, Dictionary<string, string> values, string kind)
    {
        var grid = new UniformGrid { Columns = 2 };
        parent.Children.Add(grid);
        foreach (var field in fields)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            grid.Children.Add(panel);
            var value = values.GetValueOrDefault(field, "");
            var source = Source(field);
            var opts = field switch
            {
                "Product type" => new[] { "Goods", "Service", "Combo" },
                "Sales" or "Purchase" or "Exempt" or "Freight charges" => ["Yes", "No"],
                "Payment type" => ["Receive", "Send"],
                "State" => ["Draft", "Recorded", "Cancelled"],
                "Tax type" => ["Sales", "Purchases", "None"],
                _ => null
            };
            var rate = field is "Sales taxes" or "Purchase taxes";
            var label = field switch
            {
                "Date" or "Last update" => field + " (yyyy-MM-dd)",
                "Sales taxes" or "Purchase taxes" or "Percentage" => field + " (%)",
                _ => field
            };
            if (opts is not null || rate || source is not null && source != kind)
            {
                var items = opts ?? (rate ? Rates(settings, field == "Purchase taxes") : SetupDialog.Choices(settings, source!));
                var box = SetupDialog.Choice(owner, items, value, opts is null);
                box.IsEnabled = write;
                AdminDialogs.AddField(panel, owner, label, box);
                _controls[field] = box;
                if (field == "HS code")
                    box.SelectionChanged += (_, _) =>
                    {
                        if (box.SelectedItem is not string code) return;
                        var mapping = settings.FirstOrDefault(x => x.Kind == "HS codes" && !x.Archived && x.Name == code);
                        Set("UOM", mapping?.Get("UOM") ?? "");
                        Set("HS code description", mapping?.Get("HS code description") ?? SetupView.Description(code));
                    };
            }
            else
            {
                var area = field is "Internal notes" or "HS code description";
                var text = AdminDialogs.AddText(panel, owner, label, area ? 4000 : 250, value);
                text.IsReadOnly = !write || field is "Contact" or "FBR fetch status" || field == "Currency" && InvoiceSetup.IsPayment(kind);
                if (area)
                {
                    text.AcceptsReturn = true;
                    text.TextWrapping = TextWrapping.Wrap;
                    text.Height = 80;
                    text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                }
                _controls[field] = text;
            }
        }
    }

    public static IEnumerable<string> Rates(SetupEntry[] settings, bool purchase) =>
        settings.Where(x => !x.Archived && x.Kind == "Taxes" && x.Get("Tax type") == (purchase ? "Purchases" : "Sales"))
            .Select(x => x.Get("Percentage")).Concat(InvoiceSetup.Rates);

    private static string? Source(string field) => field switch
    {
        "UOM" or "Packing" => field, "Sale type" => "Sale types", "HS code" => "HS codes",
        "SRO" => "SRO codes", "Item serial number" => "Item serial numbers", "Category" => "Product categories",
        "Payment method" => "Payment methods", "Company bank account" => "Bank accounts", "Journal" => "Journals",
        "FBR taxes" or "FED" or "Withholding tax" or "Further tax" or "Extra tax" => "Taxes", _ => null
    };

    public void Set(string field, string value)
    {
        if (_controls.GetValueOrDefault(field) is ComboBox box)
            box.Text = value;
        else if (_controls.GetValueOrDefault(field) is TextBox text)
            text.Text = value;
    }

    public string Read(string field) => _controls[field] is ComboBox box ? box.Text.Trim() : ((TextBox)_controls[field]).Text.Trim();

    public Dictionary<string, string> Values() => _controls.Keys.Where(key => Read(key) != "").ToDictionary(key => key, Read);
}
