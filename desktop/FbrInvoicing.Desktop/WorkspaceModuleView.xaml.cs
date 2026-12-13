using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace FbrInvoicing.Desktop;

public partial class WorkspaceModuleView : UserControl
{
    private InvoicingApi _api = null!;
    private Func<Func<Task>, Task> _run = null!;
    private Session? _session;
    private string _route = "";
    private string? _pendingBody;
    private Guid _pendingId;

    public WorkspaceModuleView() => InitializeComponent();

    internal void Connect(InvoicingApi api, Func<Func<Task>, Task> run) => (_api, _run) = (api, run);

    internal async Task OpenAsync(string route, Session session)
    {
        _route = route;
        _session = session;
        var (title, summary, pendingMessage) = Page(route);
        PageTitle.Text = title;
        PageSummary.Text = summary;
        DataPanel.Visibility = pendingMessage is null && route != "discuss" ? Visibility.Visible : Visibility.Collapsed;
        DiscussionPanel.Visibility = route == "discuss" ? Visibility.Visible : Visibility.Collapsed;
        PendingPanel.Visibility = pendingMessage is null ? Visibility.Collapsed : Visibility.Visible;
        PendingText.Text = pendingMessage ?? "";
        RefreshButton.Visibility = pendingMessage is null && route != "apps" ? Visibility.Visible : Visibility.Collapsed;
        ReportGrid.ItemsSource = null;
        ReportGrid.Columns.Clear();
        EmptyReport.Visibility = Visibility.Collapsed;

        if (pendingMessage is null)
            await ReloadAsync();
    }

    internal void Reset()
    {
        _session = null;
        _pendingBody = null;
        ReportGrid.ItemsSource = null;
        DiscussionFeed.ItemsSource = null;
        MessageInput.Clear();
    }

    private async Task ReloadAsync()
    {
        if (_session is not { } session)
            return;
        if (_route == "discuss")
        {
            var messages = await _api.GetWorkspaceMessagesAsync();
            DiscussionFeed.ItemsSource = messages.Select(x => new MessageRow(x.Author, x.Body, x.SentAt.ToLocalTime().ToString("dd MMM, HH:mm"))).ToArray();
            EmptyDiscussion.Visibility = messages.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            DiscussionScroll.ScrollToEnd();
            return;
        }
        var report = _route == "apps" ? AvailableApps(session) : await _api.GetWorkspaceReportAsync(_route);
        ReportGrid.Columns.Clear();
        for (var index = 0; index < report.Columns.Length; index++)
        {
            ReportGrid.Columns.Add(new DataGridTextColumn
            {
                Header = report.Columns[index], Binding = new Binding($"[{index}]"), MinWidth = 94,
                Width = new DataGridLength(index == 0 ? 1.35 : 1, DataGridLengthUnitType.Star),
                ElementStyle = (Style)FindResource("InvoiceLineText")
            });
        }
        ReportGrid.ItemsSource = report.Rows;
        EmptyReport.Visibility = report.Rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await _run(ReloadAsync);

    private async void Post_Click(object sender, RoutedEventArgs e)
    {
        if (DraftLine.Clean(MessageInput.Text) is not { } body)
        {
            MessageInput.Focus();
            return;
        }
        if (_pendingBody != body)
            (_pendingBody, _pendingId) = (body, Guid.NewGuid());
        await _run(async () =>
        {
            await _api.SendWorkspaceMessageAsync(_pendingId, body);
            _pendingBody = null;
            MessageInput.Clear();
            await ReloadAsync();
        });
    }

    private static WorkspaceReport AvailableApps(Session session)
    {
        var apps = new List<string[]> { new[] { "To-do", "Personal tasks and stages" } };
        if (session.Company is not null)
        {
            apps.AddRange([
                ["Discuss", "Company message feed"], ["Contacts", "Customers from invoices"], ["Dashboards", "Workspace totals"],
                ["Invoicing", "Sales invoices and internal reports"], ["Employees", "Company team directory"]
            ]);
        }
        if (session.CanManageAccounts)
            apps.Add(["Administration", "Company and user access"]);
        return new WorkspaceReport(["App", "Available features"], apps.ToArray());
    }

    private static (string Title, string Summary, string? Pending) Page(string route) => route switch
    {
        "discuss" => ("Discuss", "Post updates for users in your company.", null),
        "contacts" => ("Contacts", "Customer details from recent company invoices.", null),
        "dashboard" => ("Dashboards", "An overview of invoices and your open tasks.", null),
        "invoice-analysis" => ("Invoice Analysis", "Monthly totals for all saved company invoices.", null),
        "fbr-sales" => ("FBR Sale Report", "Internal monthly totals from locally confirmed invoices.", null),
        "fbr-hs" => ("FBR HS Code Report", "Items from locally confirmed invoices, grouped by HS code and unit.", null),
        "team" => ("Employees", "Active accounts in your company workspace.", null),
        "products" => ("Products", "Products used on recent company invoices.", null),
        "configuration" => ("Configuration", "Invoice defaults and integration status.", null),
        "credits" => ("Credit Notes", "Customer corrections and returns.", "Credit note numbering and posting are pending."),
        "payments" => ("Payments", "Customer payment records.", "Payment recording and reconciliation are pending."),
        "vendors" => ("Vendors", "Supplier invoicing.", "Vendor records and purchase bills are pending."),
        _ => ("Apps", "Workspace modules available to your account.", null)
    };

    private sealed record MessageRow(string Author, string Body, string SentLabel);
}
