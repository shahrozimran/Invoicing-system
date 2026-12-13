using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace FbrInvoicing.Desktop;

public partial class MainWindow
{
    private string _register = "invoices";
    private string _editingRegister = "invoices";
    private SetupEntry[] _settings = [];
    private InvoiceDetails? _buyerSnapshot;
    private decimal _discount;
    private string? _furtherTax;
    private bool IsPurchase => _editingRegister is "bills" or "refunds";

    private void InitializeInvoicing()
    {
        foreach (var kind in InvoiceSetup.Fields.Keys.Where(k => k != "Products" && !InvoiceSetup.IsPayment(k))
                     .Concat(["FBR logs", "Archived invoices"]))
        {
            var button = new Button
            {
                Content = kind, ToolTip = kind, Style = (Style)FindResource("NavChild"),
                CommandParameter = kind switch { "Archived invoices" => "archive", "FBR logs" => "fbr-logs", _ => kind }
            };
            button.Click += ModuleNav_Click;
            ConfigLinks.Children.Add(button);
        }
        DocumentTypeBox.ItemsSource = InvoiceSetup.Types;
        AutoPostBox.ItemsSource = InvoiceSetup.AutoPost;
        InitializeColumns();
        AdvanceChoiceBox.SelectionChanged += (_, _) =>
        {
            if (!_writingFields && Chosen(AdvanceChoiceBox) is null)
                AdvanceTaxBox.Clear();
            RefreshAdvance();
        };
        PaymentTermsBox.SelectionChanged += (_, _) => CalculateDueDate();
        InvoiceDateBox.SelectedDateChanged += (_, _) => CalculateDueDate();
        SetRegister("invoices");
    }

    private Button RegisterButton() => _register switch
    {
        "credits" => NavCredits, "bills" => NavBills, "refunds" => NavRefunds,
        "archive" => ConfigLinks.Children.OfType<Button>().Single(button => Equals(button.CommandParameter, "archive")),
        _ => NavDrafts
    };

    private void InitializeColumns()
    {
        var menu = ColumnButton.ContextMenu = new ContextMenu { PlacementTarget = ColumnButton };
        foreach (var field in InvoiceSetup.LineFields.Concat(["Discount", "Tax amount", "Total gross amount"]))
        {
            var column = LinesGrid.Columns.FirstOrDefault(x => Equals(x.Header, field));
            if (column is null)
            {
                column = new DataGridTextColumn
                {
                    Header = field, Binding = new Binding($"[{field}]"), Width = Math.Max(118, field.Length * 8 + 28),
                    Visibility = Visibility.Collapsed, ElementStyle = (Style)FindResource("InvoiceLineText")
                };
                LinesGrid.Columns.Add(column);
            }
            var option = new MenuItem { Header = field, IsCheckable = true, StaysOpenOnClick = true };
            option.Click += (_, _) => column.Visibility = option.IsChecked ? Visibility.Visible : Visibility.Collapsed;
            menu.Items.Add(option);
        }
    }

    private void Columns_Click(object sender, RoutedEventArgs e) => ColumnButton.ContextMenu.IsOpen = true;

    private void DisplayHistory(SandboxHistory? history)
    {
        FbrSummary.Text = $"FBR status    {history?.Status ?? "Draft"}          Sandbox attempts    {history?.Count ?? 0}";
        FbrRequest.Text = history?.Request is { Length: > 0 } request ? request : "No request sent";
        FbrResponse.Text = history?.Response is { Length: > 0 } response ? response : "No response received";
    }

    private async void Sandbox_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _revision is not Guid revision || !AdminDialogs.Confirm(this, "Validate in FBR sandbox",
            "Send seller, buyer and invoice details to the FBR test service? Use test data only. This does not file an invoice.", "Validate"))
            return;
        await RunAsync(async () => DisplayHistory(await _api.ValidateAsync(_draftKey, revision)));
    }

    private void SetRegister(string route)
    {
        _register = route;
        var (title, action) = route switch
        {
            "credits" => ("Credit notes", "New credit note"),
            "bills" => ("Bills", "New bill"),
            "refunds" => ("Refunds", "New refund"),
            "archive" => ("Archived invoices", ""),
            _ => ("Invoices", "New invoice")
        };
        BackLabel.Text = RegisterTitle.Text = title;
        NewLabel.Text = action;
        DraftsGrid.Columns[1].Header = route is "bills" or "refunds" ? "Vendor" : "Customer";
        RegisterHint.Text = route == "archive" ? "Select a document to restore it." : _session?.Company?.Name ?? "";
        ArchiveButton.Content = route == "archive" ? "Restore" : "Archive";
        ArchiveButton.Visibility = _session?.CanEditDrafts == true ? Visibility.Visible : Visibility.Collapsed;
        NewDraftButton.Visibility = route != "archive" ? ArchiveButton.Visibility : Visibility.Collapsed;
        _drafts.Clear();
    }

    private async void Archive_Click(object sender, RoutedEventArgs e)
    {
        if (DraftsGrid.SelectedItem is not DraftSummary row || _session?.CanEditDrafts != true)
        {
            ShowMessage("Select a document first.");
            return;
        }
        await RunAsync(async () =>
        {
            await _api.ArchiveAsync(row);
            await ReadDraftsAsync(true);
        });
    }

    private async void BackToRegister_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !ConfirmDiscard())
            return;
        _dirty = false;
        ShowPanel(DraftListView);
        await RunAsync(() => ReadDraftsAsync(true));
    }

    private void SetChoice(ComboBox box, string kind, string? value)
    {
        box.ItemsSource = new[] { "" }.Concat(SetupDialog.Choices(_settings, kind)).Append(value ?? "").Distinct().ToArray();
        box.SelectedItem = value ?? "";
    }

    private static string? Chosen(ComboBox box) => DraftLine.Clean(box.SelectedItem as string);
    private void Checked_Click(object sender, RoutedEventArgs e) => MarkChanged();

    private void PopulateInfo(DraftDetails? draft)
    {
        var info = draft?.Details?.Other ?? new InvoiceInfo();
        _editingRegister = draft?.Register ?? _register;
        _discount = 0;
        _furtherTax = null;
        BuyerLabel.Text = IsPurchase ? "Vendor *" : "Customer *";
        BillInfo.Visibility = IsPurchase ? Visibility.Visible : Visibility.Collapsed;
        DocumentTypeBox.SelectedItem = draft is null && _register is "credits" or "refunds" ? "Credit Note" : info.DocumentType;
        SetChoice(PaymentTermsBox, "Payment terms", draft?.Details?.PaymentTerms);
        SetChoice(BankBox, "Bank accounts", info.RecipientBank);
        SetChoice(FiscalPositionBox, "Fiscal positions", info.FiscalPosition);
        SetChoice(PaymentMethodBox, "Payment methods", info.PaymentMethod);
        SetChoice(AdvanceChoiceBox, "Advance taxes", info.AdvanceTaxName);
        AutoPostBox.SelectedItem = info.AutoPost;
        CheckedBox.IsChecked = info.Checked;
        CustomerRefBox.Text = info.CustomerReference ?? "";
        SalespersonBox.Text = info.Salesperson ?? "";
        PaymentRefBox.Text = info.PaymentReference ?? "";
        IncotermBox.Text = info.Incoterm ?? "";
        IncotermLocationBox.Text = info.IncotermLocation ?? "";
        DeliveryDateBox.SelectedDate = info.DeliveryDate?.ToDateTime(TimeOnly.MinValue);
        DueDateBox.SelectedDate = info.DueDate?.ToDateTime(TimeOnly.MinValue);
        AccountingDateBox.SelectedDate = info.AccountingDate?.ToDateTime(TimeOnly.MinValue) ?? (IsPurchase ? DateTime.Today : null);
        BillRefBox.Text = info.BillReference ?? "";
    }

    private InvoiceInfo ReadInfo()
    {
        var type = Chosen(DocumentTypeBox)!;
        return new InvoiceInfo
        {
            Register = IsPurchase ? _editingRegister : type == "Credit Note" ? "credits" : "invoices",
            DocumentType = type, CustomerReference = DraftLine.Clean(CustomerRefBox.Text),
            Salesperson = DraftLine.Clean(SalespersonBox.Text), RecipientBank = Chosen(BankBox),
            PaymentReference = DraftLine.Clean(PaymentRefBox.Text), DeliveryDate = Date(DeliveryDateBox),
            DueDate = Date(DueDateBox), Incoterm = DraftLine.Clean(IncotermBox.Text),
            IncotermLocation = DraftLine.Clean(IncotermLocationBox.Text), FiscalPosition = Chosen(FiscalPositionBox),
            PaymentMethod = Chosen(PaymentMethodBox), AutoPost = Chosen(AutoPostBox)!, Checked = CheckedBox.IsChecked == true,
            AdvanceTaxName = Chosen(AdvanceChoiceBox), BillReference = DraftLine.Clean(BillRefBox.Text),
            AccountingDate = Date(AccountingDateBox)
        };

        static DateOnly? Date(DatePicker box) => box.SelectedDate is DateTime date ? DateOnly.FromDateTime(date) : null;
    }

    private void RefreshAdvance()
    {
        if (_writingFields)
            return;
        var setting = _settings.FirstOrDefault(x => x.Kind == "Advance taxes" && !x.Archived && x.Name == Chosen(AdvanceChoiceBox));
        if (setting is null) return;
        AdvanceTaxBox.Text =
            decimal.Round(_lines.Sum(x => x.ValueExcludingTax) * setting.Number("Percentage") / 100, 2, MidpointRounding.AwayFromZero).ToString("0.00");
    }

    private void CalculateDueDate()
    {
        if (_writingFields || InvoiceDateBox.SelectedDate is not { } date)
            return;
        var term = Chosen(PaymentTermsBox);
        var custom = _settings.FirstOrDefault(x => x.Kind == "Payment terms" && !x.Archived && x.Name == term);
        try
        {
            DueDateBox.SelectedDate = custom?.Get("Days") is { Length: > 0 } ? date.AddDays((int)custom.Number("Days")) : term switch
            {
                "Immediate Payment" => date,
                "15 Days" or "21 Days" or "30 Days" or "45 Days" => date.AddDays(int.Parse(term[..2])),
                "End of Following Month" => new DateTime(date.Year, date.Month, 1).AddMonths(2).AddDays(-1),
                "10 Days after End of Next Month" => new DateTime(date.Year, date.Month, 1).AddMonths(2).AddDays(9),
                "30% Now, Balance 60 Days" => date.AddDays(60),
                "2/7 Net 30" => date.AddDays(30),
                "90 days, on the 10th" => NextTenth(date.AddDays(90)),
                _ => null
            };
        }
        catch (ArgumentOutOfRangeException) { DueDateBox.SelectedDate = null; }

        static DateTime NextTenth(DateTime day) => new DateTime(day.Year, day.Month, 10).AddMonths(day.Day > 10 ? 1 : 0);
    }
}
