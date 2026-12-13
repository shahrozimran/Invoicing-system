using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace FbrInvoicing.Desktop;

internal sealed partial class ContactEditor
{
    private readonly InvoicingApi _api;
    private readonly bool _canEdit;
    private readonly Guid _id;
    private readonly Window _dialog;
    private readonly StackPanel _panel;
    private readonly TabControl _tabs;
    private readonly TextBlock _status;
    private ContactEntry? _entry;
    private byte[]? _photo;
    private bool _changed;
    private bool _working;

    private ContactEditor(Window owner, InvoicingApi api, ContactEntry? entry, bool canEdit)
    {
        _api = api;
        _entry = entry;
        _canEdit = canEdit;
        _id = entry?.Id ?? Guid.NewGuid();
        _photo = entry?.Photo;
        (_dialog, _panel) = AdminDialogs.CreateDialog(owner, entry?.Fields.Name ?? "New contact",
            Math.Min(940, SystemParameters.WorkArea.Width - 32), scrollContent: false);
        _dialog.ResizeMode = ResizeMode.CanResize;
        _dialog.SizeToContent = SizeToContent.Manual;
        _dialog.Height = Math.Min(785, SystemParameters.WorkArea.Height - 28);
        _dialog.MinHeight = Math.Min(550, _dialog.Height);
        _dialog.MinWidth = Math.Min(680, _dialog.Width);
        var root = new DockPanel { Margin = new Thickness(24, 18, 24, 18) };
        _panel.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(_panel, Dock.Top);
        root.Children.Add(_panel);
        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 2) };
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        footer.Children.Add(_status);
        _tabs = new TabControl { Style = Style("EditorTabStrip") };
        root.Children.Add(_tabs);
        _dialog.Content = root;
        _dialog.Closing += (_, args) => args.Cancel |= _working;
        Build(footer);
    }

    public static bool Show(Window owner, InvoicingApi api, ContactEntry? entry, bool canEdit)
    {
        var editor = new ContactEditor(owner, api, entry, canEdit);
        editor._dialog.ShowDialog();
        return editor._changed;
    }

    private void Build(StackPanel footer)
    {
        var fields = _entry?.Fields ?? new ContactFields();
        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        _panel.Children.Add(toolbar);
        var invoiced = AddButton(toolbar, "", async () =>
        {
            if (_entry is not { } saved)
                return;
            await PerformAsync(() => ContactPicker.ShowInvoicesAsync(_dialog, _api, saved.Id));
        });

        var general = NewTab("Contact details");
        var (left, right) = FormColumns(general);
        var identity = Section(left, "Identity");
        var contact = Section(right, "Communication");
        var type = Select(identity, "Contact type", ContactOptions.Types, fields.Type);
        var name = Text(identity, "Name *", 160, fields.Name);
        var parent = Text(identity, "Company name", 160, fields.ParentCompany);
        var title = Text(identity, "Title", 80, fields.Title);
        var job = Text(identity, "Job position", 100, fields.JobPosition);
        var phone = Text(contact, "Phone", 40, fields.Phone);
        var mobile = Text(contact, "Mobile", 40, fields.Mobile);
        var email = Text(contact, "Email", 160, fields.Email);
        var website = Text(contact, "Website", 250, fields.Website);
        var tags = Text(contact, "Tags", 250, fields.Tags);
        tags.ToolTip = "Enter tags separated by commas.";
        void ShowIndividualFields()
        {
            var visibility = Selected(type) == "Individual" ? Visibility.Visible : Visibility.Collapsed;
            foreach (var field in new[] { parent, title, job })
                field.Visibility = AutomationProperties.GetLabeledBy(field).Visibility = visibility;
        }
        type.SelectionChanged += (_, _) => ShowIndividualFields();
        ShowIndividualFields();
        var address = Section(left, "Address");
        var readAddress = AddressFields(address, fields.Address, out var state, stateRequired: true);
        BuildPhoto(Section(right, "Photo or logo"));

        var tax = NewTab("Tax & FBR");
        var (registration, billingTax) = Columns(tax, "Tax registration", "Tax preferences");
        var ntn = Text(registration, "NTN", 40, fields.Ntn);
        ntn.ToolTip = "Enter / if the NTN does not apply.";
        var buyerType = Select(registration, "Buyer type", ContactOptions.BuyerTypes, fields.BuyerType);
        var cnic = Text(registration, "CNIC", 40, fields.Cnic);
        var strn = Text(registration, "STRN", 40, fields.Strn);
        var advance = Text(billingTax, "Advance tax", 100, fields.AdvanceTax);
        var further = Text(billingTax, "Further tax", 100, fields.FurtherTax);
        var discount = Text(billingTax, "Discount %", 12, fields.DiscountPercent.ToString("0.####", CultureInfo.CurrentCulture));
        var terms = Text(billingTax, "Terms & conditions", 4000, fields.TermsAndConditions, multiline: true);
        var (fbr, verification) = Columns(tax, "FBR status", "FBR lookup");
        var fbrStatus = Text(fbr, "FBR STATL status", 80, _entry?.FbrStatlStatus, readOnly: true);
        var fbrCode = Text(fbr, "FBR STATL status code", 24, _entry?.FbrStatlStatusCode, readOnly: true);
        var lookupHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush("Muted"), Margin = new Thickness(0, 0, 0, 8) };
        verification.Children.Add(lookupHint);
        var fetchRegistration = AddButton(verification, "Fetch registration type from FBR");
        var fetchStatl = AddButton(verification, "Fetch STATL status from FBR");
        fetchRegistration.Click += async (_, _) => await FetchAsync("registration");
        fetchStatl.Click += async (_, _) => await FetchAsync("statl");

        string? CurrentTaxId() => new ContactFields { Ntn = Value(ntn), Cnic = Value(cnic) }.TaxId;
        void UpdateIndicators()
        {
            var savedId = _entry?.Fields.TaxId;
            var taxId = CurrentTaxId();
            var matches = taxId == savedId;
            invoiced.Content = $"Invoiced   PKR {_entry?.InvoicedAmount ?? 0:N2}";
            invoiced.IsEnabled = _entry is not null;
            fbrStatus.Text = matches ? _entry?.FbrStatlStatus ?? "" : "";
            fbrCode.Text = matches ? _entry?.FbrStatlStatusCode ?? "" : "";
            fetchRegistration.IsEnabled = fetchStatl.IsEnabled = _canEdit && _entry is { Archived: false } && matches && taxId is not null;
            lookupHint.Text = _entry switch
            {
                { Archived: true } => "Restore this contact to run an FBR lookup.",
                _ when _entry is null || !matches || taxId is null => "Save an NTN or CNIC to enable these lookups.",
                _ => "A lookup sends the saved NTN or CNIC to FBR and updates this contact."
            };
        }

        Task FetchAsync(string kind) => PerformAsync(async () =>
        {
            if (_entry is not { } saved)
                return;
            _entry = await _api.LookupContactAsync(saved.Id, saved.Revision, kind);
            if (kind == "registration")
                buyerType.SelectedItem = _entry.Fields.BuyerType;
            _changed = true;
            UpdateIndicators();
            ShowStatus(kind == "registration" ? "Buyer type updated from FBR." : "STATL status updated from FBR.");
        });

        ntn.TextChanged += (_, _) => UpdateIndicators();
        cnic.TextChanged += (_, _) => UpdateIndicators();
        UpdateIndicators();

        var relatedTab = NewTab("Contacts & addresses");
        var relatedRows = AddCollection(relatedTab, "Related contacts and addresses", fields.RelatedContacts,
            row => $"{row.Label}  ·  {row.Type}", EditRelated);

        var transactions = NewTab("Sales & purchase");
        var (sales, purchase) = Columns(transactions, "Sales", "Purchase");
        var salesperson = Text(sales, "Salesperson", 160, fields.Salesperson);
        var saleTerms = Text(sales, "Sales payment terms", 160, fields.SalesPaymentTerms);
        var saleMethod = Text(sales, "Sales payment method", 160, fields.SalesPaymentMethod);
        var pricelist = Text(sales, "Sales pricelist", 160, fields.SalesPricelist);
        var purchaseTerms = Text(purchase, "Purchase payment terms", 160, fields.PurchasePaymentTerms);
        var purchaseMethod = Text(purchase, "Purchase payment method", 160, fields.PurchasePaymentMethod);
        var fiscalPosition = Text(purchase, "Fiscal position", 160, fields.FiscalPosition);
        var (identifiers, classification) = Columns(transactions, "Identifiers", "Classification");
        var companyId = Text(identifiers, "Company ID", 80, fields.CompanyIdentifier);
        var reference = Text(identifiers, "Reference", 100, fields.Reference);
        var industry = Text(classification, "Industry", 160, fields.Industry);

        var billing = NewTab("Invoicing");
        var (delivery, electronic) = Columns(billing, "Billing preferences", "Electronic invoicing");
        var sending = Select(delivery, "Invoice sending", ["", .. ContactOptions.SendingMethods], fields.InvoiceSending);
        var autoPost = Select(delivery, "Auto-post bills", ContactOptions.AutoPostOptions, fields.AutoPostBills);
        var format = Select(electronic, "eInvoice format", ["", .. ContactOptions.EInvoiceFormats], fields.EInvoiceFormat);
        var scheme = Text(electronic, "Peppol ID scheme", 160, fields.PeppolIdScheme);
        var endpoint = Text(electronic, "eInvoice endpoint ID", 160, fields.EInvoiceEndpointId);
        var banks = AddCollection(billing, "Bank accounts", fields.BankAccounts,
            row => string.Join("  ·  ", new[] { row.AccountNumber, row.Bank, row.SendMoney ? "Send money enabled" : null }.OfType<string>()), EditBank);
        var notes = Text(NewTab("Internal notes"), "Internal notes", 10000, fields.InternalNotes, multiline: true);
        notes.MinHeight = 175;

        var buttons = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        footer.Children.Add(buttons);
        if (_canEdit && _entry is { } existing)
        {
            var archive = AddButton(buttons, existing.Archived ? "Restore contact" : "Archive contact", () => PerformAsync(async () =>
            {
                var saved = _entry!;
                var action = saved.Archived ? "Restore contact" : "Archive contact";
                if (!AdminDialogs.Confirm(_dialog, action,
                    "This action uses the saved contact. Any unsaved edits in this window will be discarded.", action))
                    return;
                _entry = await _api.SaveContactAsync(saved.Id, new ContactSave(saved.Revision, saved.Fields, saved.Photo, !saved.Archived));
                _changed = true;
            }, closeWhenChanged: true), margin: new Thickness());
            DockPanel.SetDock(archive, Dock.Left);
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(actions);
        var close = AddButton(actions, _canEdit ? "Cancel" : "Close", () => { _dialog.Close(); return Task.CompletedTask; });
        close.IsCancel = true;
        if (!_canEdit)
            return;

        AddButton(actions, "Save contact", () => PerformAsync(async () =>
        {
            var mainAddress = readAddress();
            if (Value(name) is not { } contactName || mainAddress.State is null)
            {
                _tabs.SelectedIndex = 0;
                FocusField(Value(name) is null ? name : state);
                ShowStatus("Enter the name and state or province.", error: true);
                return;
            }
            var rate = 0m;
            var discountText = Value(discount);
            const NumberStyles discountNumberStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (discountText is not null
                && !decimal.TryParse(discountText, discountNumberStyle, CultureInfo.CurrentCulture, out rate)
                && !decimal.TryParse(discountText, discountNumberStyle, CultureInfo.InvariantCulture, out rate))
            {
                _tabs.SelectedIndex = 1;
                FocusField(discount);
                ShowStatus("Enter a valid discount percentage.", error: true);
                return;
            }
            if (rate is < 0 or > 100 || decimal.Round(rate, 4) != rate)
            {
                _tabs.SelectedIndex = 1;
                FocusField(discount);
                ShowStatus("Enter a discount from 0 to 100 with up to four decimal places.", error: true);
                return;
            }

            var input = new ContactFields
            {
                Name = contactName, Type = Selected(type)!, ParentCompany = Value(parent), Title = Value(title),
                JobPosition = Value(job), Address = mainAddress, Phone = Value(phone), Mobile = Value(mobile),
                Email = Value(email), Website = Value(website), Tags = Value(tags), Ntn = Value(ntn), BuyerType = Selected(buyerType)!,
                Cnic = Value(cnic), Strn = Value(strn), AdvanceTax = Value(advance), FurtherTax = Value(further),
                DiscountPercent = rate, TermsAndConditions = Value(terms), RelatedContacts = [.. relatedRows],
                Salesperson = Value(salesperson), SalesPaymentTerms = Value(saleTerms), SalesPaymentMethod = Value(saleMethod),
                SalesPricelist = Value(pricelist), PurchasePaymentTerms = Value(purchaseTerms), PurchasePaymentMethod = Value(purchaseMethod),
                FiscalPosition = Value(fiscalPosition), CompanyIdentifier = Value(companyId), Reference = Value(reference),
                Industry = Value(industry), BankAccounts = [.. banks], InvoiceSending = Selected(sending), EInvoiceFormat = Selected(format),
                PeppolIdScheme = Value(scheme), EInvoiceEndpointId = Value(endpoint), AutoPostBills = Selected(autoPost)!,
                InternalNotes = Value(notes)
            };
            _entry = await _api.SaveContactAsync(_id, new ContactSave(_entry?.Revision ?? Guid.Empty, input, _photo, _entry?.Archived ?? false));
            _changed = true;
        }, closeWhenChanged: true), "Action", new Thickness());
        _dialog.Loaded += (_, _) => name.Focus();
    }

    private async Task PerformAsync(Func<Task> action, bool closeWhenChanged = false)
    {
        if (_working)
            return;
        var previouslyChanged = _changed;
        var completed = false;
        _working = true;
        ((Panel)_dialog.Content).IsEnabled = false;
        ShowStatus("");
        if (closeWhenChanged)
            _changed = false;
        try
        {
            await action();
            completed = _changed;
        }
        catch (Exception exception) when (MainWindow.IsConnectionOrApiError(exception))
        {
            ShowStatus(MainWindow.Explain(exception), error: true);
        }
        finally
        {
            _changed |= previouslyChanged;
            _working = false;
            ((Panel)_dialog.Content).IsEnabled = true;
        }
        if (closeWhenChanged && completed)
            _dialog.Close();
    }

    private void ShowStatus(string message, bool error = false)
    {
        _status.Text = message;
        _status.Foreground = Brush(error ? "Error" : "Teal");
    }

    private static void FocusField(TextBox field) => field.Dispatcher.BeginInvoke(() =>
    {
        field.BringIntoView();
        field.Focus();
    });

    private Style Style(string name) => (Style)_dialog.FindResource(name);
    private Brush Brush(string name) => (Brush)_dialog.FindResource(name);
    private static string? Value(TextBox text) => DraftLine.Clean(text.Text);
    private static string? Selected(ComboBox box) => DraftLine.Clean(box.SelectedItem as string);

    private StackPanel NewTab(string title)
    {
        var panel = new StackPanel { Margin = new Thickness(4, 14, 14, 4) };
        _tabs.Items.Add(new TabItem { Header = title, Content = new ScrollViewer
        {
            Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        } });
        return panel;
    }

    private (StackPanel, StackPanel) Columns(StackPanel parent, string leftTitle, string rightTitle)
    {
        var (left, right) = FormColumns(parent);
        return (Section(left, leftTitle), Section(right, rightTitle));
    }

    private static (StackPanel, StackPanel) FormColumns(StackPanel parent)
    {
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        parent.Children.Add(columns);
        var left = new StackPanel();
        var right = new StackPanel();
        Grid.SetColumn(right, 2);
        columns.Children.Add(left);
        columns.Children.Add(right);
        return (left, right);
    }

    private StackPanel Section(Panel parent, string label)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = label, Style = Style("SectionTitle"), FontSize = 16, Margin = new Thickness(0, 0, 0, 10) });
        parent.Children.Add(new Border { Style = Style("Card"), Child = content, Padding = new Thickness(15), Margin = new Thickness(0, 0, 0, 12) });
        return content;
    }

    private TextBox Text(StackPanel panel, string label, int max, string? value, bool multiline = false, bool readOnly = false)
    {
        var field = AdminDialogs.AddText(panel, _dialog, label, max, value);
        field.IsReadOnly = readOnly || !_canEdit;
        if (multiline)
        {
            field.AcceptsReturn = true;
            field.TextWrapping = TextWrapping.Wrap;
            field.VerticalContentAlignment = VerticalAlignment.Top;
            field.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            field.MinHeight = 82;
            field.MaxHeight = 300;
        }
        return field;
    }

    private ComboBox Select(StackPanel panel, string label, string[] options, string? value)
    {
        var field = new ComboBox { ItemsSource = options, SelectedItem = value ?? "", Style = Style("Select"), IsEnabled = _canEdit };
        AdminDialogs.AddField(panel, _dialog, label, field);
        return field;
    }

    private Button AddButton(Panel panel, string label, Func<Task>? action = null, string style = "Secondary", Thickness? margin = null)
    {
        var button = new Button { Style = Style(style), Content = label, Margin = margin ?? new Thickness(0, 0, 7, 6) };
        if (action is not null)
            button.Click += async (_, _) => await action();
        panel.Children.Add(button);
        return button;
    }

    private Func<ContactAddress> AddressFields(StackPanel panel, ContactAddress address, out TextBox stateField, bool stateRequired = false)
    {
        var street = Text(panel, "Street", 160, address.Street);
        var street2 = Text(panel, "Street 2", 160, address.Street2);
        var (cityColumn, stateColumn) = FormColumns(panel);
        var city = Text(cityColumn, "City", 80, address.City);
        var state = Text(stateColumn, stateRequired ? "State / province *" : "State / province", 80, address.State);
        stateField = state;
        var (zipColumn, countryColumn) = FormColumns(panel);
        var zip = Text(zipColumn, "ZIP / postal code", 24, address.Zip);
        var country = Text(countryColumn, "Country", 80, address.Country);
        return () => new ContactAddress(Value(street), Value(street2), Value(city), Value(state), Value(zip), Value(country));
    }

    private void BuildPhoto(StackPanel panel)
    {
        var image = new Image { Stretch = Stretch.Uniform, MaxHeight = 98 };
        var placeholder = new TextBlock { Text = "No photo", Foreground = Brush("Muted"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var layers = new Grid();
        layers.Children.Add(placeholder);
        layers.Children.Add(image);
        panel.Children.Add(new Border { Background = Brush("Canvas"), CornerRadius = new CornerRadius(12),
            Child = layers, Height = 106, Width = 106, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) });
        var buttons = new WrapPanel();
        panel.Children.Add(buttons);
        Button? remove = null;
        void Preview()
        {
            image.Source = null;
            if (_photo is not null)
            {
                try { image.Source = DecodePhoto(_photo, 160); }
                catch (Exception exception) when (exception is IOException or NotSupportedException or ArgumentException or InvalidOperationException) { }
            }
            placeholder.Visibility = image.Source is null ? Visibility.Visible : Visibility.Collapsed;
            if (remove is not null)
                remove.IsEnabled = _photo is not null;
        }
        if (_canEdit)
        {
            AddButton(buttons, "Choose image", () =>
            {
                var file = new OpenFileDialog { Filter = "PNG or JPEG|*.png;*.jpg;*.jpeg", CheckFileExists = true };
                if (file.ShowDialog(_dialog) != true)
                    return Task.CompletedTask;
                try
                {
                    using var stream = File.OpenRead(file.FileName);
                    if (stream.Length > 10 * 1024 * 1024)
                        throw new IOException();
                    using var source = new MemoryStream();
                    stream.CopyTo(source);
                    var bitmap = DecodePhoto(source.ToArray(), 288);
                    BitmapEncoder encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var output = new MemoryStream();
                    encoder.Save(output);
                    if (output.Length > ContactOptions.PhotoLimit)
                    {
                        output.SetLength(0);
                        encoder = new JpegBitmapEncoder { QualityLevel = 87 };
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        encoder.Save(output);
                    }
                    _photo = output.ToArray();
                    Preview();
                    ShowStatus("");
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException
                    or ArgumentException or InvalidOperationException)
                {
                    ShowStatus("Choose a readable PNG or JPEG image under 10 MB.", error: true);
                }
                return Task.CompletedTask;
            });
            remove = AddButton(buttons, "Remove image", () => { _photo = null; Preview(); return Task.CompletedTask; });
        }
        Preview();
    }

    private static BitmapImage DecodePhoto(byte[] bytes, int size)
    {
        using var input = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder) || decoder.Frames.Count == 0)
            throw new NotSupportedException();
        var frame = decoder.Frames[0];
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > 40_000_000)
            throw new NotSupportedException();
        input.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = input;
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (width >= height)
            image.DecodePixelWidth = Math.Min(width, size);
        else
            image.DecodePixelHeight = Math.Min(height, size);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
