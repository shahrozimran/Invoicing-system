using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace FbrInvoicing.Desktop;

internal sealed partial class ContactEditor
{
    private List<T> AddCollection<T>(StackPanel parent, string title, T[] values, Func<T, string> label,
        Func<T?, T?> showEditor) where T : class
    {
        var records = values.ToList();
        var panel = Section(parent, title);
        var empty = new TextBlock { Text = "No entries yet.", Foreground = Brush("Muted"), Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(empty);
        var list = new ListBox { BorderBrush = Brush("Line"), MinHeight = 60, MaxHeight = 215, Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetName(list, title);
        panel.Children.Add(list);
        var commands = new WrapPanel();
        panel.Children.Add(commands);
        var add = AddButton(commands, "Add");
        var open = AddButton(commands, _canEdit ? "Edit" : "View");
        var remove = AddButton(commands, "Remove");
        add.Click += (_, _) =>
        {
            if (records.Count < ContactOptions.ChildLimit && showEditor(null) is { } value)
            {
                records.Add(value);
                Refresh(records.Count - 1);
            }
        };
        open.Click += (_, _) => Open();
        remove.Click += (_, _) =>
        {
            var index = list.SelectedIndex;
            if (index >= 0)
            {
                records.RemoveAt(index);
                Refresh(Math.Min(index, records.Count - 1));
            }
        };
        add.Visibility = remove.Visibility = _canEdit ? Visibility.Visible : Visibility.Collapsed;
        list.SelectionChanged += (_, _) => open.IsEnabled = remove.IsEnabled = list.SelectedIndex >= 0;
        list.MouseDoubleClick += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject element && ItemsControl.ContainerFromElement(list, element) is ListBoxItem)
                Open();
        };
        list.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter && list.SelectedIndex >= 0)
            {
                args.Handled = true;
                Open();
            }
        };
        Refresh(-1);
        return records;

        void Refresh(int selectedIndex)
        {
            list.ItemsSource = records.Select(label).ToArray();
            list.SelectedIndex = selectedIndex;
            open.IsEnabled = remove.IsEnabled = selectedIndex >= 0;
            add.IsEnabled = records.Count < ContactOptions.ChildLimit;
            list.Visibility = records.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            empty.Visibility = records.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Open()
        {
            var index = list.SelectedIndex;
            if (index >= 0 && showEditor(records[index]) is { } replacement && _canEdit)
            {
                records[index] = replacement;
                Refresh(index);
            }
        }
    }

    private RelatedContact? EditRelated(RelatedContact? value)
    {
        var (dialog, panel) = AdminDialogs.CreateDialog(_dialog, value is null ? "Add contact or address" : value.Type, 530);
        var type = Select(panel, "Address type", ContactOptions.AddressTypes, value?.Type ?? "Contact");
        var name = Text(panel, "Name", 160, value?.Name);
        var title = Text(panel, "Title", 80, value?.Title);
        var job = Text(panel, "Job position", 100, value?.JobPosition);
        var phone = Text(panel, "Phone", 40, value?.Phone);
        var mobile = Text(panel, "Mobile", 40, value?.Mobile);
        var email = Text(panel, "Email", 160, value?.Email);
        var address = AddressFields(panel, value?.Address ?? new ContactAddress(), out _);
        var notes = Text(panel, "Notes", 4000, value?.Notes, multiline: true);
        RelatedContact? result = null;
        if (_canEdit)
        {
            AdminDialogs.AddActions(panel, _dialog, dialog, "Apply", () =>
            {
                var kind = Selected(type)!;
                var location = address();
                if (kind == "Contact" && Value(name) is null)
                    return "Enter the contact name.";
                if (kind != "Contact" && location.FullAddress is null)
                    return "Enter at least one address field.";
                result = new RelatedContact(kind, Value(name), Value(title), Value(job), Value(phone), Value(mobile), Value(email), location, Value(notes));
                return null;
            });
        }
        else
            AddButton(panel, "Close", () => { dialog.Close(); return Task.CompletedTask; }).IsCancel = true;
        dialog.ShowDialog();
        return result;
    }

    private ContactBankAccount? EditBank(ContactBankAccount? value)
    {
        var (dialog, panel) = AdminDialogs.CreateDialog(_dialog, value is null ? "Add bank account" : "Bank account");
        var number = Text(panel, "Account number *", 80, value?.AccountNumber);
        var bank = Text(panel, "Bank", 160, value?.Bank);
        var send = new CheckBox { Content = "Send money", IsChecked = value?.SendMoney ?? false, IsEnabled = _canEdit,
            ToolTip = "This saves a preference for the bank account." };
        panel.Children.Add(send);
        ContactBankAccount? result = null;
        if (_canEdit)
        {
            AdminDialogs.AddActions(panel, _dialog, dialog, "Apply", () =>
            {
                if (Value(number) is not { } accountNumber)
                    return "Enter the account number.";
                result = new ContactBankAccount(accountNumber, Value(bank), send.IsChecked == true);
                return null;
            });
        }
        else
            AddButton(panel, "Close", () => { dialog.Close(); return Task.CompletedTask; }).IsCancel = true;
        dialog.ShowDialog();
        return result;
    }
}
