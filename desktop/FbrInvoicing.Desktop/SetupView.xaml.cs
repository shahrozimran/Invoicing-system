using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace FbrInvoicing.Desktop;

public partial class SetupView : UserControl
{
    private static readonly Lazy<Dictionary<string, string>> Tariff = new(() =>
    {
        using var file = typeof(SetupView).Assembly.GetManifestResourceStream("FbrInvoicing.Desktop.Assets.Pct2026-27.txt")!;
        using var reader = new StreamReader(file);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(row => row.Split('\t', 2)).ToDictionary(parts => parts[0], parts => parts.ElementAtOrDefault(1) ?? "");
    });

    internal static string Description(string code) => Tariff.Value.GetValueOrDefault(code, "");
    internal static IEnumerable<string> Defaults(string kind) => kind switch
    {
        "Payment terms" => InvoiceSetup.Terms,
        "Sale types" => InvoiceSetup.SaleTypes,
        "HS codes" => Tariff.Value.Keys,
        "UOM" => InvoiceSetup.Units,
        "Packing" => InvoiceSetup.Units.Skip(1),
        "Taxes" => InvoiceSetup.Rates.Select(rate => rate + "%"),
        "Currencies" => ["PKR"],
        "Product categories" => ["All"],
        "Payment methods" => ["Manual Payment"],
        "Journals" => ["Bank", "Cash"],
        _ => []
    };

    private InvoicingApi _api = null!;
    private Func<Func<Task>, Task> _run = null!;
    private string _kind = "";
    private SetupEntry[] _entries = [];
    private bool _write;
    public SetupView() => InitializeComponent();

    internal async Task OpenAsync(InvoicingApi api, Func<Func<Task>, Task> run, string kind, bool write)
    {
        _api = api;
        _run = run;
        _kind = kind;
        _write = write;
        Title.Text = kind;
        Hint.Text = kind switch
        {
            "HS codes" => "Pakistan Customs Tariff 2026–27 • Search by code or description. Verify the classification and unit with FBR.",
            "Taxes" => "Editable rate choices. Fetch current FBR rates by transaction, supplier province and date.",
            "Customer payments" or "Vendor payments" => "Record a payment in PKR against a saved contact.",
            "Products" => "Choose a saved product from Catalog when entering an invoice.",
            _ => "Company settings and reference values"
        };
        _entries = [];
        Archived.IsChecked = false;
        Search.Clear();
        Rows.ItemsSource = null;
        Rows.Columns.Clear();
        foreach (var field in InvoiceSetup.Fields[kind].Take(kind == "Products" ? 10 : 12))
            Rows.Columns.Add(new DataGridTextColumn { Header = field, Width = field == "HS code description" ? 305 : field == InvoiceSetup.Fields[kind][0] ? 176 : 148,
                Binding = new Binding($"Values[{field}]") { FallbackValue = "" }, ElementStyle = (Style)FindResource("InvoiceLineText") });
        Rows.Columns.Add(new DataGridTextColumn { Header = "Source", Binding = new Binding(nameof(Row.Source)), Width = 114 });
        NewButton.Visibility = ArchiveButton.Visibility = write ? Visibility.Visible : Visibility.Collapsed;
        FetchButton.Visibility = write && kind is "HS codes" or "Sale types" or "Item serial numbers" or "SRO codes"
            or "UOM" or "Taxes" or "Countries (FBR province setup)" ? Visibility.Visible : Visibility.Collapsed;
        await Reload();
    }

    internal void Reset()
    {
        _entries = [];
        _kind = "";
        Rows.ItemsSource = null;
        Search.Clear();
    }

    private async Task Reload()
    {
        _entries = await _api.SetupAsync();
        Render();
    }

    private void Render()
    {
        if (_kind.Length == 0)
            return;
        var archived = Archived.IsChecked == true;
        ArchiveButton.Content = archived ? "Restore" : "Archive";
        var values = _entries.Where(x => x.Kind == _kind && x.Archived == archived).ToList();
        var rows = values.Select(x => new Row(x, "Company"));
        if (!archived)
        {
            var names = values.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            rows = rows.Concat(Defaults(_kind).Where(x => !names.Contains(x)).Select(x =>
            {
                var fields = new Dictionary<string, string> { [InvoiceSetup.Fields[_kind][0]] = x };
                if (_kind == "HS codes" && Description(x) is { Length: > 0 } text)
                    fields["HS code description"] = text;
                if (_kind == "Taxes")
                {
                    fields["Percentage"] = x.TrimEnd('%');
                    fields["Tax type"] = "Sales";
                }
                return new Row(new SetupEntry(Guid.Empty, Guid.Empty, _kind, fields), _kind == "HS codes" ? "PCT 2026–27" : "Default");
            }));
        }
        var query = Search.Text.Trim();
        var filtered = rows.Where(row => query == "" || row.Entry.Values.Values.Any(value =>
            value.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        Rows.ItemsSource = filtered;
        Count.Text = $"{filtered.Length:N0} entries";
        UpdateActions();
    }

    private void UpdateActions()
    {
        var row = Rows.SelectedItem as Row;
        EditButton.IsEnabled = row is not null;
        EditButton.Content = row?.Entry.Id == Guid.Empty && _write ? "Customize" : "Open selected";
        ArchiveButton.IsEnabled = row is not null && row.Entry.Id != Guid.Empty;
    }

    private void Selected(object sender, SelectionChangedEventArgs e) => UpdateActions();
    private void Filter(object sender, RoutedEventArgs e) => Render();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await _run(Reload);
    private async void New_Click(object sender, RoutedEventArgs e) => await Edit(null);
    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (Rows.SelectedItem is Row row)
            await Edit(row.Entry);
    }

    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject element && ItemsControl.ContainerFromElement(Rows, element) is DataGridRow)
            Edit_Click(sender, e);
    }

    private async Task Edit(SetupEntry? entry)
    {
        if (SetupDialog.Edit(Window.GetWindow(this), _api, _kind, entry, _entries, _write))
            await _run(Reload);
    }

    private async void Archive_Click(object sender, RoutedEventArgs e)
    {
        if (_write && Rows.SelectedItem is Row row && row.Entry.Id != Guid.Empty)
            await _run(async () =>
            {
                await _api.SaveSettingAsync(row.Entry with { Archived = !row.Entry.Archived });
                await Reload();
            });
    }

    private async void Fetch_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var kind = _kind;
        var request = new ReferenceRequest(kind, DateOnly.FromDateTime(DateTime.Today));
        if (kind is "Taxes" or "SRO codes" or "Item serial numbers")
        {
            var (dialog, panel) = AdminDialogs.CreateDialog(owner, "FBR reference filters");
            var date = new DatePicker { SelectedDate = DateTime.Today, Style = (Style)FindResource("InvoiceDate") };
            AdminDialogs.AddField(panel, owner, "Effective date", date);
            var province = kind == "Item serial numbers" ? null : AdminDialogs.AddText(panel, owner, "Supplier province ID", 10);
            var id = AdminDialogs.AddText(panel, owner, kind switch
            {
                "Taxes" => "Transaction type ID", "SRO codes" => "Rate ID", _ => "SRO ID (optional)"
            }, 10);
            AdminDialogs.AddActions(panel, owner, dialog, "Fetch", () =>
            {
                int.TryParse(province?.Text, out var origin);
                int.TryParse(id.Text, out var reference);
                if (date.SelectedDate is not { } selected || province is not null && origin <= 0
                    || (province is not null || id.Text != "") && reference <= 0)
                    return "Enter a date and valid numeric reference IDs.";
                request = new ReferenceRequest(kind, DateOnly.FromDateTime(selected), origin, reference, reference, reference);
                return null;
            });
            if (dialog.ShowDialog() != true)
                return;
        }
        ReferenceItem[]? found = null;
        await _run(async () => found = await _api.ReferencesAsync(request));
        if (found is null || InvoiceDialogs.Choose(owner, "FBR references", "Search by code or description", found,
                row => $"{row.Code}  ·  {row.Label}") is not { } item)
            return;
        var fields = InvoiceSetup.Fields[kind];
        var values = new Dictionary<string, string>();
        if (kind == "Countries (FBR province setup)")
        {
            values["Country name"] = "Pakistan";
            values["Country code"] = "PK";
            values["Province"] = item.Label;
            values["FBR province ID"] = item.Code;
        }
        else if (kind == "Taxes")
        {
            values["Tax name"] = item.Label;
            values["Percentage"] = item.Rate ?? "";
            values["FBR rate ID"] = item.Code;
            values["Tax type"] = "Sales";
        }
        else
        {
            values[fields[0]] = kind == "HS codes" ? item.Code : item.Label;
            values[fields[1]] = kind == "HS codes" ? item.Label : item.Code;
            if (kind == "SRO codes")
                values["FBR rate ID"] = request.Rate.ToString()!;
        }
        await Edit(new SetupEntry(Guid.Empty, Guid.Empty, kind, values));
    }

    private sealed record Row(SetupEntry Entry, string Source)
    {
        public Dictionary<string, string> Values => Entry.Values;
    }
}
