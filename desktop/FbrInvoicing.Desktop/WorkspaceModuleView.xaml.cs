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
        _displayed = null;
        _session = session;
        var (title, summary, pendingMessage) = Page(route);
        Filters.Visibility = route is "invoice-analysis" or "fbr-sales" or "fbr-hs" ? Visibility.Visible : Visibility.Collapsed;
        HsFilter.Visibility = BrandFilter.Visibility = StatusFilter.Visibility = route is "fbr-sales" or "fbr-hs" ? Visibility.Visible : Visibility.Collapsed;
        StartDate.SelectedDate = EndDate.SelectedDate = null;
        Brand.Clear();
        Hs.Clear();
        FbrStatus.ItemsSource = new[] { "All", "Draft", "Pending", "Sandbox valid", "Failed" };
        FbrStatus.SelectedIndex = 0;
        Details.Visibility = route == "fbr-hs" ? Visibility.Visible : Visibility.Collapsed;
        Details.IsChecked = false;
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
        _displayed = null;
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
        var report = _route == "apps" ? AvailableApps(session) : await _api.GetWorkspaceReportAsync(_route, Query());
        _displayed = report;
        ReportGrid.Columns.Clear();
        for (var index = 0; index < report.Columns.Length; index++)
        {
            ReportGrid.Columns.Add(new DataGridTextColumn
            {
                Header = report.Columns[index], Binding = new Binding($"[{index}]"), MinWidth = report.Columns.Length > 8 ? 134 : 100,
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
                ["Discuss", "Company message feed"], ["Contacts", "Company contacts"], ["Dashboards", "Workspace totals"],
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
        "dashboard" => ("Dashboards", "An overview of invoices and your open tasks.", null),
        "invoice-analysis" => ("Invoice Analysis", "Monthly totals for all saved company invoices.", null),
        "fbr-sales" => ("FBR Sale Report", "Product lines from locally confirmed sales invoices in PKR.", null),
        "fbr-hs" => ("FBR HS Code Report", "Confirmed sales in PKR by HS code and unit. Select Detailed to see individual lines.", null),
        "fbr-logs" => ("FBR logs", "Sandbox validation attempts for this company. No production submissions.", null),
        "team" => ("Employees", "Active accounts in your company workspace.", null),
        _ => ("Apps", "Workspace modules available to your account.", null)
    };

    private sealed record MessageRow(string Author, string Body, string SentLabel);
}
