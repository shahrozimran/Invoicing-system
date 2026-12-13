using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FbrInvoicing.Desktop;

public partial class MainWindow
{
    private async void Activity_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _revision is null) return;
        var id = _draftKey;
        InvoiceFeed? initial = null;
        await RunAsync(async () => initial = await _api.FeedAsync(id));
        if (initial is null) return;

        var feed = initial;
        var (dialog, panel) = AdminDialogs.CreateDialog(this, "Invoice activity", 760);
        var search = AdminDialogs.AddText(panel, this, "Search this company conversation", 150);
        var list = new ListBox { Height = 202, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        panel.Children.Add(list);
        var followers = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
        panel.Children.Add(followers);
        var controls = new WrapPanel();
        panel.Children.Add(controls);
        var follow = Action(controls, "Follow");
        var download = Action(controls, "Save attachment");
        Action(controls, "Refresh").Click += async (_, _) => await Run(async () => Show(await _api.FeedAsync(id)));
        var compose = new StackPanel();
        panel.Children.Add(compose);
        var text = AdminDialogs.AddText(compose, this, "Message, internal note or activity for your company", 4000);
        text.Height = 72;
        text.AcceptsReturn = true;
        text.TextWrapping = TextWrapping.Wrap;
        var actions = new WrapPanel();
        compose.Children.Add(actions);
        Action(actions, "Send message").Click += async (_, _) => await Post(new InvoiceUpdate("Message", text.Text));
        Action(actions, "Log note").Click += async (_, _) => await Post(new InvoiceUpdate("Note", text.Text));
        var due = new DatePicker { SelectedDate = DateTime.Today, Width = 146, Style = (Style)FindResource("InvoiceDate") };
        actions.Children.Add(due);
        Action(actions, "Schedule activity").Click += async (_, _) =>
            await Post(new InvoiceUpdate("Activity", text.Text, due.SelectedDate is DateTime day ? DateOnly.FromDateTime(day) : null));
        Action(actions, "Attach file").Click += async (_, _) =>
        {
            var pick = new OpenFileDialog { Filter = "PDF or image up to 3 MB|*.pdf;*.png;*.jpg;*.jpeg" };
            if (pick.ShowDialog(dialog) != true) return;
            await Run(async () =>
            {
                using var file = pick.OpenFile();
                if (file.Length is 0 or > 3145728)
                {
                    MessageBox.Show(dialog, "Choose a non-empty file up to 3 MB.");
                    return;
                }
                var data = new byte[file.Length];
                await file.ReadExactlyAsync(data);
                Show(await _api.PostAsync(id, Guid.NewGuid(), new InvoiceUpdate("File", pick.SafeFileName, File: data)));
            });
        };
        follow.Click += async (_, _) => await Post(new InvoiceUpdate(feed.Following ? "Unfollow" : "Follow", "Invoice"));
        list.SelectionChanged += (_, _) => download.IsEnabled = list.SelectedItem is ListBoxItem { Tag: InvoiceEvent { Kind: "File" } };
        download.Click += async (_, _) =>
        {
            if (list.SelectedItem is not ListBoxItem { Tag: InvoiceEvent { Kind: "File" } item }) return;
            var save = new SaveFileDialog { FileName = item.Body };
            if (save.ShowDialog(dialog) == true)
                await Run(async () => await File.WriteAllBytesAsync(save.FileName, await _api.InvoiceFileAsync(id, item.Id)));
        };
        if (_session?.CanEditDrafts != true || _register == "archive")
            follow.Visibility = compose.Visibility = Visibility.Collapsed;
        var busy = false;
        dialog.Closing += (_, args) => args.Cancel |= busy;
        search.TextChanged += (_, _) => Show(feed);
        Show(feed);
        dialog.ShowDialog();

        Button Action(Panel target, string label)
        {
            var button = new Button { Content = label, Style = (Style)FindResource("Quiet"), Margin = new Thickness(3, 0, 3, 6) };
            target.Children.Add(button);
            return button;
        }

        void Show(InvoiceFeed data)
        {
            feed = data;
            follow.Content = feed.Following ? "Unfollow" : "Follow";
            followers.Text = $"Followers ({feed.Followers.Length})   " + string.Join(", ", feed.Followers);
            list.Items.Clear();
            download.IsEnabled = false;
            foreach (var entry in data.Events)
            {
                var label = $"{entry.Author}    ·    {entry.Kind}    ·    {entry.Created.ToLocalTime():dd MMM yyyy HH:mm}";
                if (entry.Due is { } date) label += $"    ·    Due {date:dd MMM yyyy}";
                label += Environment.NewLine + entry.Body;
                if (label.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                    list.Items.Add(new ListBoxItem { Tag = entry, Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap } });
            }
        }

        async Task Run(Func<Task> operation)
        {
            busy = true;
            panel.IsEnabled = false;
            try { await operation(); }
            catch (Exception ex) when (IsConnectionOrApiError(ex) || ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(dialog, IsConnectionOrApiError(ex) ? Explain(ex) : "Windows could not access this file.");
            }
            finally { busy = false; panel.IsEnabled = true; }
        }

        Task Post(InvoiceUpdate entry) => Run(async () =>
        {
            Show(await _api.PostAsync(id, Guid.NewGuid(), entry));
            if (entry.Kind is "Activity" or "Message" or "Note") text.Clear();
        });
    }
}
