using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FbrInvoicing.Desktop;

internal static class ContactPicker
{
    public static async Task<CustomerSuggestion?> ChooseAsync(Window owner, InvoicingApi api, bool purchase = false)
    {
        var first = await api.ListContactsAsync();
        var (dialog, panel) = Create(owner, purchase ? "Find vendor" : "Find customer", 670);
        var search = AdminDialogs.AddText(panel, owner, "Search contacts by name or tax ID", 160);
        var records = new ListBox { Height = 248, Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetName(records, "Matching contacts");
        panel.Children.Add(records);
        var error = Status(panel, owner);
        var commands = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(commands);
        var find = Button(commands, owner, "Search");
        var previous = Button(commands, owner, "Previous");
        var next = Button(commands, owner, "Next");

        var cancel = Button(commands, owner, "Cancel");
        cancel.IsCancel = true;
        var select = Button(commands, owner, purchase ? "Use vendor" : "Use customer", "Action");
        ContactSummary[] items = [];
        CustomerSuggestion? selected = null;
        var offset = 0;
        string? query = null;
        var busy = false;
        dialog.Closing += (_, args) => args.Cancel |= busy;
        Display(first);
        find.Click += async (_, _) => await SearchAsync(DraftLine.Clean(search.Text), 0);
        previous.Click += async (_, _) => await SearchAsync(query, offset - 48);
        next.Click += async (_, _) => await SearchAsync(query, offset + 48);
        search.KeyDown += async (_, args) =>
        {
            if (args.Key != Key.Enter)
                return;
            args.Handled = true;
            await SearchAsync(DraftLine.Clean(search.Text), 0);
        };
        select.Click += async (_, _) => await UseAsync();
        records.SelectionChanged += (_, _) => select.IsEnabled = records.SelectedIndex >= 0;
        records.MouseDoubleClick += async (_, args) =>
        {
            if (args.OriginalSource is DependencyObject element && ItemsControl.ContainerFromElement(records, element) is ListBoxItem)
                await UseAsync();
        };
        records.KeyDown += async (_, args) =>
        {
            if (args.Key != Key.Enter)
                return;
            args.Handled = true;
            await UseAsync();
        };
        dialog.Loaded += (_, _) => search.Focus();
        return dialog.ShowDialog() == true ? selected : null;

        void Display(ContactPage page)
        {
            items = page.Items;
            records.ItemsSource = items.Select(row => string.Join("  ·  ", new[] { row.Name, row.TaxId, row.Location }
                .Where(value => !string.IsNullOrWhiteSpace(value)))).ToArray();
            records.SelectedIndex = items.Length == 0 ? -1 : 0;
            select.IsEnabled = items.Length > 0;
            previous.IsEnabled = offset > 0;
            next.IsEnabled = page.HasMore;
            error.Text = items.Length == 0 ? "No matching contacts. Add the contact in Contacts first." : "";
        }

        Task SearchAsync(string? requested, int start) => RunAsync(async () =>
        {
            var page = await api.ListContactsAsync(start, requested);
            offset = start;
            query = requested;
            Display(page);
        });

        Task UseAsync()
        {
            var index = records.SelectedIndex;
            if (index < 0)
                return Task.CompletedTask;
            return RunAsync(async () =>
            {
                var saved = await api.GetContactAsync(items[index].Id);
                if (saved.Archived)
                {
                    error.Text = "This contact was archived. Refresh the search and choose another contact.";
                    return;
                }
                var fields = saved.Fields;
                var billing = fields.RelatedContacts.FirstOrDefault(row => row.Type == "Invoice Address")?.Address ?? fields.Address;
                selected = new CustomerSuggestion(fields.Name, fields.TaxId, fields.BuyerType, billing.State ?? fields.Address.State,
                    billing.FullAddress, saved.Id, purchase ? fields.PurchasePaymentTerms : fields.SalesPaymentTerms,
                    fields.TermsAndConditions, purchase ? 0 : fields.DiscountPercent, purchase ? null : fields.AdvanceTax,
                    purchase ? null : fields.FurtherTax, purchase ? fields.PurchasePaymentMethod : fields.SalesPaymentMethod,
                    fields.FiscalPosition, purchase ? null : fields.Salesperson);
            });
        }

        async Task RunAsync(Func<Task> action)
        {
            if (busy)
                return;
            busy = true;
            panel.IsEnabled = false;
            dialog.Cursor = Cursors.Wait;
            dialog.ForceCursor = true;
            error.Text = "";
            try { await action(); }
            catch (Exception exception) when (MainWindow.IsConnectionOrApiError(exception)) { error.Text = MainWindow.Explain(exception); }
            finally
            {
                busy = false;
                panel.IsEnabled = true;
                dialog.ForceCursor = false;
                dialog.ClearValue(FrameworkElement.CursorProperty);
            }
            if (selected is not null)
                dialog.DialogResult = true;
        }
    }

    public static async Task ShowInvoicesAsync(Window owner, InvoicingApi api, Guid contactId)
    {
        var page = await api.ListDraftsAsync(0, status: "Confirmed", contactId: contactId);
        var (dialog, panel) = Create(owner, "Confirmed invoices", 760);
        var list = new DataGrid { Style = (Style)owner.FindResource("Table"), Height = 278, IsReadOnly = true };
        list.Columns.Add(Column("Invoice date", nameof(InvoiceRow.Date), 110));
        list.Columns.Add(Column("Customer", nameof(InvoiceRow.Buyer), new DataGridLength(1, DataGridLengthUnitType.Star)));
        list.Columns.Add(Column("Reference", nameof(InvoiceRow.Reference), 146));
        list.Columns.Add(Column("Amount (PKR)", nameof(InvoiceRow.Amount), 130));
        panel.Children.Add(list);
        var status = Status(panel, owner);
        var commands = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.Add(commands);
        var previous = Button(commands, owner, "Previous");
        var next = Button(commands, owner, "Next");
        var close = Button(commands, owner, "Close");
        close.IsCancel = true;
        var offset = 0;
        var busy = false;
        dialog.Closing += (_, args) => args.Cancel |= busy;
        Display(page);
        previous.Click += async (_, _) => await LoadAsync(offset - 50);
        next.Click += async (_, _) => await LoadAsync(offset + 50);
        dialog.ShowDialog();

        void Display(DraftPage value)
        {
            list.ItemsSource = value.Items.Select(row => new InvoiceRow(row.InvoiceDate.ToString("dd MMM yyyy"), row.BuyerName,
                row.CustomerReference ?? "", (row.PreTaxTotal + row.SalesTaxTotal).ToString("N2"))).ToArray();
            status.Text = value.Items.Length == 0 ? "No confirmed invoices are linked to this contact." : "";
            previous.IsEnabled = offset > 0;
            next.IsEnabled = value.HasMore;
        }

        async Task LoadAsync(int start)
        {
            if (busy)
                return;
            busy = true;
            panel.IsEnabled = false;
            try
            {
                var result = await api.ListDraftsAsync(start, status: "Confirmed", contactId: contactId);
                offset = start;
                Display(result);
            }
            catch (Exception exception) when (MainWindow.IsConnectionOrApiError(exception)) { status.Text = MainWindow.Explain(exception); }
            finally { busy = false; panel.IsEnabled = true; }
        }
    }

    private static (Window, StackPanel) Create(Window owner, string title, int width) =>
        AdminDialogs.CreateDialog(owner, title, Math.Min(width, SystemParameters.WorkArea.Width - 24));

    private static Button Button(Panel panel, Window owner, string content, string style = "Secondary")
    {
        var button = new Button { Content = content, Style = (Style)owner.FindResource(style), Margin = new Thickness(0, 0, 7, 4) };
        panel.Children.Add(button);
        return button;
    }

    private static TextBlock Status(Panel panel, Window owner)
    {
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)owner.FindResource("Muted"),
            Margin = new Thickness(0, 5, 0, 8) };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        panel.Children.Add(status);
        return status;
    }

    private static DataGridTextColumn Column(string header, string property, DataGridLength width) =>
        new() { Header = header, Binding = new System.Windows.Data.Binding(property), Width = width };

    private sealed record InvoiceRow(string Date, string Buyer, string Reference, string Amount);
}
