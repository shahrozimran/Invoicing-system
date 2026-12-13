using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FbrInvoicing.Desktop;

public partial class MainWindow : Window
{
    private readonly InvoicingApi _api = new();
    private readonly ObservableCollection<DraftSummary> _drafts = [];
    private readonly List<DraftLine> _lines = [];
    private Session? _session;
    private bool _canEditInvoice;
    private Guid _draftKey;
    private Guid? _revision;
    private bool _attemptedCreate;
    private bool _writingFields;
    private bool _dirty;
    private bool _busy;
    private int _nextOffset;
    private string? _invoiceQuery;
    private string? _invoiceStatus;
    private Button? _activeSidebarButton;

    public MainWindow()
    {
        InitializeComponent();
        TodoPane.Connect(_api, RunAsync, message => ShowMessage(message));
        ModulePane.Connect(_api, RunAsync);
        DraftsGrid.ItemsSource = _drafts;
        AccountStatusButton.IsEnabled = false;
        SetUpUpdates();
        Loaded += (_, _) => UserIdBox.Focus();
        Closed += (_, _) => _api.Dispose();
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        var userId = UserIdBox.Text.Trim();
        var password = PasswordInputBox.Password;
        if (userId.Length == 0 || password.Length == 0)
        {
            SetSignInStatus("Enter your user ID and password.", error: true);
            return;
        }

        _busy = true;
        SignInView.IsEnabled = false;
        SetSignInStatus("Signing in…");
        try
        {
            await InstalledDemo.EnsureReadyAsync();
            _session = await _api.SignInAsync(userId, password);
        }
        catch (Exception exception) when (IsConnectionOrApiError(exception))
        {
            SetSignInStatus(Explain(exception), error: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            SetSignInStatus("Windows could not start the local demo. Check that the installation folder and local app data are accessible.", error: true);
        }
        finally
        {
            PasswordInputBox.Clear();
            SignInView.IsEnabled = true;
            _busy = false;
        }
        if (_session is null)
        {
            PasswordInputBox.Focus();
            return;
        }

        CompanyLabel.Text = _session.Company?.Name ?? "Platform administration";
        UserLabel.Text = _session.DisplayName;
        RoleLabel.Text = _session.RoleLabel;
        CompanyNavigation.Visibility = CompanyModules.Visibility = _session.Company is null ? Visibility.Collapsed : Visibility.Visible;
        NavAdmin.Visibility = _session.CanManageAccounts ? Visibility.Visible : Visibility.Collapsed;
        AddCompanyButton.Visibility = _session.IsPlatformAdministrator ? Visibility.Visible : Visibility.Collapsed;
        NewDraftButton.Visibility = _session.CanEditDrafts ? Visibility.Visible : Visibility.Collapsed;
        SignInView.Visibility = Visibility.Collapsed;
        WorkspaceView.Visibility = Visibility.Visible;
        if (_session.Company is null)
        {
            ShowPanel(AdminView);
            await RunAsync(() => LoadAdminAsync());
        }
        else
        {
            ShowPanel(DraftListView);
            await RunAsync(() => ReadDraftsAsync(reset: true));
        }
    }

    private async void ShowDrafts_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !ConfirmDiscard())
            return;
        _dirty = false;
        ShowPanel(DraftListView);
        await RunAsync(() => ReadDraftsAsync(reset: true));
    }

    private async void RefreshDrafts_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(() => ReadDraftsAsync(reset: true));

    private async void ModuleNav_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _session is not { } session || sender is not Button { CommandParameter: string route } source
            || !ConfirmDiscard())
            return;
        _dirty = false;
        var isTodo = route is "board" or "list" or "activity";
        ShowPanel(isTodo ? TodoPane : ModulePane);
        HighlightSidebar(source);
        if (isTodo)
            await RunAsync(() => TodoPane.OpenAsync(route));
        else
            await RunAsync(() => ModulePane.OpenAsync(route, session));
    }

    private async void MoreDrafts_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(() => ReadDraftsAsync(reset: false));

    private async void SearchInvoices_Click(object sender, RoutedEventArgs e) => await ApplyInvoiceFiltersAsync();

    private async void InvoiceStatusFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_session?.Company is not null && DraftListView.IsVisible)
            await ApplyInvoiceFiltersAsync();
    }

    private async void InvoiceSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        await ApplyInvoiceFiltersAsync();
    }

    private Task ApplyInvoiceFiltersAsync() =>
        RunAsync(async () =>
        {
            var query = DraftLine.Clean(InvoiceSearchBox.Text);
            var status = (InvoiceStatusFilter.SelectedItem as ComboBoxItem)?.Tag as string;
            await ReadDraftsAsync(reset: true, query, status);
        });

    private Task ReadDraftsAsync(bool reset) => ReadDraftsAsync(reset, _invoiceQuery, _invoiceStatus);

    private async Task ReadDraftsAsync(bool reset, string? query, string? status)
    {
        var offset = reset ? 0 : _nextOffset;
        var page = await _api.ListDraftsAsync(offset, query, status);
        _invoiceQuery = query;
        _invoiceStatus = status;
        if (reset)
            _drafts.Clear();
        foreach (var draft in page.Items)
        {
            if (_drafts.All(item => item.Id != draft.Id))
                _drafts.Add(draft);
        }
        _nextOffset = offset + page.Items.Length;
        MoreDraftsButton.Visibility = page.HasMore ? Visibility.Visible : Visibility.Collapsed;
        EmptyDrafts.Visibility = _drafts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyDraftsText.Text = query is null && status is null ? "No saved invoices for this company." : "No invoices match your filters.";
        DraftCount.Text = _drafts.Count == 1 ? "1 invoice shown" : $"{_drafts.Count} invoices shown";
    }

    private void NewDraft_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _session?.CanEditDrafts != true)
            return;
        ClearMessage();
        PopulateEditor(null);
        EditorTabs.SelectedIndex = 0;
        ShowPanel(DraftEditorView);
        BuyerBox.Focus();
    }

    private async void OpenDraft_Click(object sender, RoutedEventArgs e)
    {
        if (DraftsGrid.SelectedItem is not DraftSummary draft)
        {
            ShowMessage("Select an invoice first.");
            return;
        }
        await OpenDraftAsync(draft.Id);
    }

    private async void Drafts_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject element
            || ItemsControl.ContainerFromElement(DraftsGrid, element) is not DataGridRow { Item: DraftSummary draft })
            return;
        await OpenDraftAsync(draft.Id);
    }

    private async void Drafts_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DraftsGrid.SelectedItem is not DraftSummary draft)
            return;
        e.Handled = true;
        await OpenDraftAsync(draft.Id);
    }

    private Task OpenDraftAsync(Guid id) => RunAsync(async () =>
    {
        var draft = await _api.GetDraftAsync(id);
        PopulateEditor(draft);
        EditorTabs.SelectedIndex = 0;
        ShowPanel(DraftEditorView);
    });

    private void PopulateEditor(DraftDetails? draft)
    {
        _writingFields = true;
        try
        {
            _draftKey = draft?.Id ?? Guid.NewGuid();
            _revision = draft?.Revision;
            _attemptedCreate = false;
            var details = draft?.Details;
            BuyerBox.Text = draft?.BuyerName ?? "";
            ReferenceBox.Text = draft?.CustomerReference ?? "";
            InvoiceDateBox.SelectedDate = draft?.InvoiceDate.ToDateTime(TimeOnly.MinValue) ?? DateTime.Today;
            PaymentTermsBox.Text = details?.PaymentTerms ?? "";
            PurchaseOrderBox.Text = details?.PurchaseOrderNumber ?? "";
            DeliveryChallanBox.Text = details?.DeliveryChallan ?? "";
            GoodsReceiptBox.Text = details?.GoodsReceiptNumber ?? "";
            MakeBox.Text = details?.Make ?? "";
            VehicleNumberBox.Text = details?.VehicleNumber ?? "";
            TermsBox.Text = details?.TermsAndConditions ?? "";
            AdvanceTaxBox.Text = details?.AdvanceTax is > 0 and var advanceTax ? advanceTax.ToString("0.00") : "";
            BuyerTaxIdBox.Text = details?.BuyerTaxId ?? "";
            BuyerProvinceBox.Text = details?.BuyerProvince ?? "";
            BuyerAddressBox.Text = details?.BuyerAddress ?? "";
            SetRegistration(details?.BuyerRegistrationType);
            _lines.Clear();
            if (draft is not null)
                _lines.AddRange(draft.Lines);
            RefreshLines();
        }
        finally
        {
            _writingFields = false;
        }
        _dirty = false;

        _canEditInvoice = _session?.CanEditDrafts == true && draft?.ConfirmedAt is null;
        EditorTitle.Text = draft?.ConfirmedAt is not null ? "Confirmed invoice"
            : draft is null ? "New invoice" : _canEditInvoice ? "Edit draft" : "View draft";
        foreach (var field in new[] { BuyerBox, ReferenceBox, PaymentTermsBox, PurchaseOrderBox, DeliveryChallanBox,
            GoodsReceiptBox, MakeBox, VehicleNumberBox, TermsBox, AdvanceTaxBox, BuyerTaxIdBox, BuyerProvinceBox, BuyerAddressBox })
        {
            field.IsReadOnly = !_canEditInvoice;
        }
        InvoiceDateBox.IsEnabled = RegistrationBox.IsEnabled = _canEditInvoice;
        FindCustomerButton.Visibility = LineActions.Visibility = SaveDraftButton.Visibility =
            _canEditInvoice ? Visibility.Visible : Visibility.Collapsed;
        ConfirmDraftButton.Visibility = _canEditInvoice && draft is not null ? Visibility.Visible : Visibility.Collapsed;
        ConfirmDraftButton.IsEnabled = true;
        ReloadEditorButton.Visibility = draft is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateTotal();
        DraftSaveState.Text = draft?.ConfirmedAt is { } confirmed ? $"Confirmed locally {confirmed.ToLocalTime():dd MMM yyyy, HH:mm}"
            : draft is null ? "Unsaved draft" : $"Saved {draft.UpdatedAt.ToLocalTime():dd MMM yyyy, HH:mm}";
    }

    private async void SaveDraft_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_canEditInvoice)
            return;
        if (BuyerBox.Text.Trim().Length == 0 || InvoiceDateBox.SelectedDate is not { } date || date == DateTime.MinValue)
        {
            EditorTabs.SelectedIndex = 0;
            ShowMessage("Enter a customer name and a valid invoice date.", error: true);
            return;
        }
        if (_lines.All(line => line.Kind is not null))
        {
            EditorTabs.SelectedIndex = 1;
            ShowMessage("Add at least one product before saving this invoice.", error: true);
            return;
        }
        if (!TryAdvanceTax(out var advanceTax))
        {
            EditorTabs.SelectedIndex = 2;
            ShowMessage("Enter a nonnegative advance tax amount with up to two decimal places.", error: true);
            return;
        }
        var details = new InvoiceDetails
        {
            BuyerTaxId = DraftLine.Clean(BuyerTaxIdBox.Text),
            BuyerRegistrationType = RegistrationBox.SelectedIndex > 0
                ? (RegistrationBox.SelectedItem as ComboBoxItem)?.Content as string : null,
            BuyerProvince = DraftLine.Clean(BuyerProvinceBox.Text),
            BuyerAddress = DraftLine.Clean(BuyerAddressBox.Text),
            PurchaseOrderNumber = DraftLine.Clean(PurchaseOrderBox.Text),
            DeliveryChallan = DraftLine.Clean(DeliveryChallanBox.Text),
            GoodsReceiptNumber = DraftLine.Clean(GoodsReceiptBox.Text),
            Make = DraftLine.Clean(MakeBox.Text),
            VehicleNumber = DraftLine.Clean(VehicleNumberBox.Text),
            PaymentTerms = DraftLine.Clean(PaymentTermsBox.Text),
            TermsAndConditions = DraftLine.Clean(TermsBox.Text),
            AdvanceTax = advanceTax
        };
        var input = new DraftInput(BuyerBox.Text.Trim(), DateOnly.FromDateTime(date), DraftLine.Clean(ReferenceBox.Text),
            [.. _lines], details);
        await RunAsync(async () =>
        {
            if (_revision is null)
            {
                _attemptedCreate = true;
                ReloadEditorButton.Visibility = Visibility.Visible;
            }
            var saved = _revision is { } revision
                ? await _api.UpdateDraftAsync(_draftKey, revision, input)
                : await _api.CreateDraftAsync(_draftKey, input);
            PopulateEditor(saved);
            ShowMessage("Draft saved.");
        });
    }

    private async void ConfirmDraft_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_canEditInvoice || _dirty || _revision is not { } revision)
            return;
        if (_lines.Any(line => line.Kind is null
            && (line.HsCode is null || line.SaleType is null || line.Uom is null || line.TaxRate is null)))
        {
            EditorTabs.SelectedIndex = 1;
            ShowMessage("Enter HS code, sale type, UOM and sales tax rate for each product before confirming.", error: true);
            return;
        }
        if (!AdminDialogs.Confirm(this, "Confirm invoice", "Confirmation locks this invoice for editing.",
            "Confirm locally"))
            return;
        await RunAsync(async () =>
        {
            PopulateEditor(await _api.ConfirmDraftAsync(_draftKey, revision));
            ShowMessage("Invoice confirmed locally. FBR submission is pending integration.");
        });
    }

    private async void ReloadDraft_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy && (_revision is not null || _attemptedCreate) && ConfirmDiscard())
            await RunAsync(async () => PopulateEditor(await _api.GetDraftAsync(_draftKey)));
    }

    private void AddLine_Click(object sender, RoutedEventArgs e) => AddLine();
    private void AddSection_Click(object sender, RoutedEventArgs e) => AddLine(DraftLine.Section);
    private void AddNote_Click(object sender, RoutedEventArgs e) => AddLine(DraftLine.Note);

    private void AddLine(string? kind = null)
    {
        if (CanAddLine() && InvoiceDialogs.EditLine(this, null, kind) is { } added)
            InsertLine(added);
    }

    private bool CanAddLine()
    {
        if (_busy || !_canEditInvoice)
            return false;
        if (_lines.Count < 100)
            return true;
        ShowMessage("An invoice can have up to 100 rows.", error: true);
        return false;
    }

    private void InsertLine(DraftLine line)
    {
        var index = LinesGrid.SelectedItem is InvoiceLineRow selected ? selected.Number : _lines.Count;
        _lines.Insert(index, line);
        RefreshLines(index);
        MarkChanged();
    }

    private async void Catalog_Click(object sender, RoutedEventArgs e)
    {
        if (!CanAddLine())
            return;
        await RunAsync(async () =>
        {
            var lookups = await _api.ListInvoiceLookupsAsync();
            if (InvoiceDialogs.Choose(this, "Product catalog", "Search recent products by name or HS code", lookups.Products,
                line => string.Join(" · ", new[] { line.Description, line.HsCode, line.Uom, line.SaleType,
                    line.TaxRate is { } rate ? $"{rate:0.####}%" : null }.OfType<string>())) is { } selected)
            {
                InsertLine(selected with { Quantity = 1, Discount = 0 });
            }
        });
    }

    private async void FindCustomer_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_canEditInvoice)
            return;
        await RunAsync(async () =>
        {
            var lookups = await _api.ListInvoiceLookupsAsync();
            if (InvoiceDialogs.Choose(this, "Find customer", "Search recent customers by name or tax ID",
                lookups.Customers, customer => customer.Label) is not { } selected)
                return;
            BuyerBox.Text = selected.Name;
            BuyerTaxIdBox.Text = selected.TaxId ?? "";
            BuyerProvinceBox.Text = selected.Province ?? "";
            BuyerAddressBox.Text = selected.Address ?? "";
            SetRegistration(selected.RegistrationType);
        });
    }

    private void EditLine_Click(object sender, RoutedEventArgs e)
    {
        if (LinesGrid.SelectedItem is InvoiceLineRow row)
            EditLine(row);
        else
            ShowMessage("Select a row to edit.");
    }

    private void Lines_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject element
            && ItemsControl.ContainerFromElement(LinesGrid, element) is DataGridRow { Item: InvoiceLineRow row })
            EditLine(row);
    }

    private void EditLine(InvoiceLineRow row)
    {
        if (_busy || !_canEditInvoice || InvoiceDialogs.EditLine(this, row.Line) is not { } changed)
            return;
        _lines[row.Number - 1] = changed;
        RefreshLines(row.Number - 1);
        MarkChanged();
    }

    private void RemoveLine_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_canEditInvoice)
            return;
        if (LinesGrid.SelectedItem is not InvoiceLineRow row)
        {
            ShowMessage("Select a row to remove.");
            return;
        }
        _lines.RemoveAt(row.Number - 1);
        RefreshLines(Math.Min(row.Number - 1, _lines.Count - 1));
        MarkChanged();
    }

    private void RefreshLines(int selectedIndex = -1)
    {
        LinesGrid.ItemsSource = _lines.Select((line, index) => new InvoiceLineRow(index + 1, line)).ToArray();
        LinesGrid.SelectedIndex = selectedIndex;
        if (LinesGrid.SelectedItem is { } selected)
            LinesGrid.ScrollIntoView(selected);
        EmptyLines.Visibility = _lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetRegistration(string? type)
    {
        RegistrationBox.SelectedIndex = type switch
        {
            "Registered" => 1,
            "Unregistered" => 2,
            _ => 0
        };
    }

    private void Editor_TextChanged(object sender, TextChangedEventArgs e) => MarkChanged();
    private void Editor_DateChanged(object? sender, SelectionChangedEventArgs e) => MarkChanged();

    private void InvoiceDate_Invalid(object? sender, DatePickerDateValidationErrorEventArgs e)
    {
        e.ThrowException = false;
        InvoiceDateBox.SelectedDate = null;
        ShowMessage("Enter a valid invoice date.", error: true);
    }

    private void MarkChanged()
    {
        if (_writingFields || !_canEditInvoice || DraftEditorView?.Visibility != Visibility.Visible)
            return;
        _dirty = true;
        ConfirmDraftButton.IsEnabled = false;
        DraftSaveState.Text = "Unsaved changes";
        UpdateTotal();
    }

    private bool TryAdvanceTax(out decimal amount) =>
        InvoiceDialogs.TryAmount(string.IsNullOrWhiteSpace(AdvanceTaxBox.Text) ? "0" : AdvanceTaxBox.Text, out amount)
        && amount is >= 0 and <= 1_000_000_000_000 && decimal.Round(amount, 2) == amount;

    private void UpdateTotal()
    {
        var preTax = _lines.Sum(line => line.ValueExcludingTax);
        var salesTax = _lines.Sum(line => line.SalesTax);
        PreTaxTotalLabel.Text = $"PKR {preTax:N2}";
        SalesTaxTotalLabel.Text = $"PKR {salesTax:N2}";
        InclusiveTotalLabel.Text = $"PKR {preTax + salesTax:N2}";
        AdvanceTaxLabel.Text = TryAdvanceTax(out var advanceTax) ? $"PKR {advanceTax:N2}" : "—";
    }

    private async void ShowAdmin_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _session?.CanManageAccounts != true || !ConfirmDiscard())
            return;
        _dirty = false;
        ShowPanel(AdminView);
        await RunAsync(() => LoadAdminAsync());
    }

    private async Task LoadAdminAsync(Guid? selectCompany = null)
    {
        var selectedId = selectCompany ?? (AdminCompanies.SelectedItem as CompanySummary)?.Id;
        var companies = await _api.ListCompaniesAsync();
        AdminCompanies.ItemsSource = companies;
        AdminCompanies.SelectedItem = companies.FirstOrDefault(company => company.Id == selectedId)
            ?? companies.FirstOrDefault();
        AdminCompanies.IsEnabled = _session?.IsPlatformAdministrator == true;
        await LoadAccountsAsync();
    }

    private async Task LoadAccountsAsync()
    {
        AccountsGrid.ItemsSource = null;
        if (AdminCompanies.SelectedItem is CompanySummary company)
            AccountsGrid.ItemsSource = await _api.ListAccountsAsync(company.Id);
        EmptyAccounts.Visibility = AccountsGrid.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AccountsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AccountStatusButton is null)
            return;
        var account = AccountsGrid.SelectedItem as Session;
        AccountStatusButton.IsEnabled = account is not null;
        AccountStatusButton.Content = account is null ? "Change user status" : account.IsEnabled ? "Disable user" : "Enable user";
    }

    private async void AdminCompanies_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_busy && _session?.CanManageAccounts == true && AdminView.Visibility == Visibility.Visible)
            await RunAsync(LoadAccountsAsync);
    }

    private async void CreateCompany_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _session?.IsPlatformAdministrator != true || AdminDialogs.Company(this) is not { } data)
            return;
        await RunAsync(async () =>
        {
            var company = await _api.CreateCompanyAsync(data.Code, data.Name);
            await LoadAdminAsync(company.Id);
            ShowMessage($"Created {company.Name}.");
        });
    }

    private async void CreateAccount_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _session?.CanManageAccounts != true)
            return;
        if (AdminCompanies.SelectedItem is not CompanySummary company)
        {
            ShowMessage("Select a company to add a user.");
            return;
        }
        if (AdminDialogs.Account(this, company.Name) is not { } data)
            return;
        await RunAsync(async () =>
        {
            var account = await _api.CreateAccountAsync(company.Id, data.UserId, data.Name, data.Role, data.Password);
            await LoadAccountsAsync();
            ShowMessage($"Created user {account.UserId} for {company.Name}.");
        });
    }

    private async void AccountStatus_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsGrid.SelectedItem is not Session account)
        {
            ShowMessage("Select a user account first.");
            return;
        }
        await RunAsync(async () =>
        {
            var changed = await _api.SetAccountStatusAsync(account.Id, !account.IsEnabled);
            await LoadAccountsAsync();
            ShowMessage($"{changed.UserId} is {changed.StatusLabel.ToLowerInvariant()}.");
        });
    }

    private bool ConfirmDiscard() => !_dirty || AdminDialogs.Confirm(this, "Unsaved draft",
        "This draft has unsaved changes. Discard them to leave the editor.", "Discard changes");

    private void OnClosing(object? sender, CancelEventArgs e) => e.Cancel = _busy || !ConfirmDiscard();

    private void SignOut_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !ConfirmDiscard())
            return;
        _session = null;
        _api.SignOut();
        _dirty = false;
        _drafts.Clear();
        _invoiceQuery = _invoiceStatus = null;
        InvoiceSearchBox.Clear();
        InvoiceStatusFilter.SelectedIndex = 0;
        PopulateEditor(null);
        AccountsGrid.ItemsSource = null;
        AdminCompanies.ItemsSource = null;
        TodoPane.Reset();
        ModulePane.Reset();
        HighlightSidebar(null);
        ClearMessage();
        WorkspaceView.Visibility = Visibility.Collapsed;
        SignInView.Visibility = Visibility.Visible;
        UserIdBox.Clear();
        PasswordInputBox.Clear();
        SetSignInStatus("");
        UserIdBox.Focus();
    }

    private void ShowPanel(FrameworkElement panel)
    {
        DraftListView.Visibility = panel == DraftListView ? Visibility.Visible : Visibility.Collapsed;
        DraftEditorView.Visibility = panel == DraftEditorView ? Visibility.Visible : Visibility.Collapsed;
        AdminView.Visibility = panel == AdminView ? Visibility.Visible : Visibility.Collapsed;
        TodoPane.Visibility = panel == TodoPane ? Visibility.Visible : Visibility.Collapsed;
        ModulePane.Visibility = panel == ModulePane ? Visibility.Visible : Visibility.Collapsed;
        if (panel == DraftListView || panel == DraftEditorView)
            HighlightSidebar(NavDrafts);
        else if (panel == AdminView)
            HighlightSidebar(NavAdmin);
    }

    private void HighlightSidebar(Button? selected)
    {
        if (_activeSidebarButton is { } previous)
            previous.Tag = null;
        _activeSidebarButton = selected;
        if (selected is not null)
            selected.Tag = "Active";
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy)
            return;
        _busy = true;
        Mouse.OverrideCursor = Cursors.Wait;
        WorkArea.IsEnabled = SignOutButton.IsEnabled = NavigationPanel.IsEnabled = false;
        ClearMessage();
        try
        {
            await action();
        }
        catch (Exception exception) when (IsConnectionOrApiError(exception))
        {
            ShowMessage(Explain(exception), error: true);
        }
        finally
        {
            _busy = false;
            Mouse.OverrideCursor = null;
            WorkArea.IsEnabled = SignOutButton.IsEnabled = NavigationPanel.IsEnabled = true;
        }
    }

    private void SetSignInStatus(string message, bool error = false)
    {
        SignInStatus.Foreground = (Brush)FindResource(error ? "Error" : "Muted");
        SignInStatus.Text = message;
    }

    private void ClearMessage() => MessageBar.Visibility = Visibility.Collapsed;

    private void ShowMessage(string message, bool error = false)
    {
        MessageBar.Background = error ? new SolidColorBrush(Color.FromRgb(252, 235, 234)) : (Brush)FindResource("Mint");
        WorkspaceStatus.Foreground = (Brush)FindResource(error ? "Error" : "Ink");
        WorkspaceStatus.Text = message;
        MessageBar.Visibility = Visibility.Visible;
    }

    internal static bool IsConnectionOrApiError(Exception exception) =>
        exception is ApiException or HttpRequestException or TaskCanceledException or JsonException or InvalidDataException;

    internal static string Explain(Exception exception) => exception switch
    {
        ApiException api => api.Message,
        InvalidDataException invalid => invalid.Message,
        HttpRequestException => "The local server is unreachable. Check that the demo backend is running.",
        TaskCanceledException => "The server took too long to respond. Check the saved draft or retry.",
        _ => "The server returned an unexpected response."
    };
}
