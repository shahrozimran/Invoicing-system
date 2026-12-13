using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace FbrInvoicing.Desktop;

internal static class AdminDialogs
{
    public static CompanyForm? Company(Window owner)
    {
        var (dialog, panel) = CreateDialog(owner, "Add company");
        var code = AddText(panel, owner, "Company code", 32);
        var name = AddText(panel, owner, "Company name", 160);
        CompanyForm? result = null;
        AddActions(panel, owner, dialog, "Create company", () =>
        {
            if (string.IsNullOrWhiteSpace(code.Text) || string.IsNullOrWhiteSpace(name.Text))
                return "Enter a company code and name.";
            result = new CompanyForm(code.Text.Trim(), name.Text.Trim());
            return null;
        });
        dialog.Loaded += (_, _) => code.Focus();
        return dialog.ShowDialog() == true ? result : null;
    }

    public static AccountForm? Account(Window owner, string companyName)
    {
        var (dialog, panel) = CreateDialog(owner, $"Add user to {companyName}");
        var userId = AddText(panel, owner, "User ID", 48);
        var name = AddText(panel, owner, "Display name", 120);
        RoleOption[] roles =
        [
            new("Invoice operator", "InvoiceOperator"),
            new("Reviewer", "Reviewer"),
            new("Viewer", "Viewer"),
            new("Company administrator", "CompanyAdministrator")
        ];
        var role = new ComboBox
        {
            Style = (Style)owner.FindResource("Select"),
            ItemsSource = roles,
            DisplayMemberPath = nameof(RoleOption.Label),
            SelectedIndex = 0,
            Height = 36,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        AddField(panel, owner, "Role", role);
        var password = new PasswordBox { Style = (Style)owner.FindResource("PasswordInput"), MaxLength = 128 };
        AddField(panel, owner, "Password (12+ characters)", password);
        AccountForm? result = null;
        AddActions(panel, owner, dialog, "Create user", () =>
        {
            var localPassword = password.Password;
            if (string.IsNullOrWhiteSpace(userId.Text) || string.IsNullOrWhiteSpace(name.Text)
                || role.SelectedItem is not RoleOption selected || localPassword.Length < 12)
                return "Enter a user ID, display name, role, and a password of at least 12 characters.";
            result = new AccountForm(userId.Text.Trim(), name.Text.Trim(), selected.Value, localPassword);
            password.Clear();
            return null;
        });
        dialog.Loaded += (_, _) => userId.Focus();
        return dialog.ShowDialog() == true ? result : null;
    }

    public static bool Confirm(Window owner, string title, string message, string action)
    {
        var (dialog, panel) = CreateDialog(owner, title);
        panel.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = (Brush)owner.FindResource("Muted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });
        AddActions(panel, owner, dialog, action, () => null, defaultAction: false);
        return dialog.ShowDialog() == true;
    }

    internal static (Window Window, StackPanel Panel) CreateDialog(Window owner, string title, double width = 420, bool scrollContent = true)
    {
        var panel = new StackPanel { Margin = new Thickness(25) };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)owner.FindResource("SectionTitle"),
            FontSize = 26,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });
        var dialog = new Window
        {
            Title = title,
            Owner = owner,
            Width = width,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = (Brush)owner.FindResource("Surface"),
            FontFamily = owner.FontFamily,
            FontSize = owner.FontSize,
            MaxHeight = SystemParameters.WorkArea.Height,
            Content = scrollContent ? new ScrollViewer
            {
                Content = panel, Background = (Brush)owner.FindResource("Surface"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            } : null,
            UseLayoutRounding = true
        };
        return (dialog, panel);
    }

    internal static TextBox AddText(StackPanel panel, Window owner, string label, int maxLength, string? value = null)
    {
        var field = new TextBox { Style = (Style)owner.FindResource("Input"), MaxLength = maxLength, Text = value ?? "" };
        AddField(panel, owner, label, field);
        return field;
    }

    internal static void AddField(StackPanel panel, Window owner, string label, FrameworkElement input)
    {
        var title = new TextBlock { Text = label, Style = (Style)owner.FindResource("FieldLabel") };
        AutomationProperties.SetLabeledBy(input, title);
        input.Margin = new Thickness(0, 0, 0, 12);
        panel.Children.Add(title);
        panel.Children.Add(input);
    }

    internal static void AddActions(StackPanel panel, Window owner, Window dialog, string action, Func<string?> validate,
        bool defaultAction = true) =>
        AddAsyncActions(panel, owner, dialog, action, () => Task.FromResult(validate()), defaultAction);

    internal static void AddAsyncActions(StackPanel panel, Window owner, Window dialog, string action, Func<Task<string?>> validate,
        bool defaultAction = true)
    {
        var feedback = new TextBlock
        {
            Foreground = (Brush)owner.FindResource("Error"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed
        };
        panel.Children.Add(feedback);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true, IsDefault = !defaultAction,
            Style = (Style)owner.FindResource("Secondary") };
        buttons.Children.Add(cancel);
        var submit = new Button
        {
            Content = action,
            IsDefault = defaultAction,
            Style = (Style)owner.FindResource("Action"),
            Margin = new Thickness(8, 0, 0, 0)
        };
        var saving = false;
        dialog.Closing += (_, e) => e.Cancel |= saving;
        submit.Click += async (_, _) =>
        {
            string? error;
            saving = true;
            panel.IsEnabled = false;
            feedback.Visibility = Visibility.Collapsed;
            try
            {
                error = await validate();
            }
            finally
            {
                saving = false;
                panel.IsEnabled = true;
            }
            if (error is null)
            {
                dialog.DialogResult = true;
            }
            else
            {
                feedback.Text = error;
                feedback.Visibility = Visibility.Visible;
            }
        };
        buttons.Children.Add(submit);
        panel.Children.Add(buttons);
        if (!defaultAction)
            dialog.Loaded += (_, _) => cancel.Focus();
    }

    internal sealed record CompanyForm(string Code, string Name);
    internal sealed record AccountForm(string UserId, string Name, string Role, string Password);
    private sealed record RoleOption(string Label, string Value);
}
