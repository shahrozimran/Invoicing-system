using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FbrInvoicing.Desktop;

public partial class ContactsView : UserControl
{
    private const int PageSize = 48;
    private InvoicingApi _api = null!;
    private Func<Func<Task>, Task> _run = null!;
    private Action<string> _notice = null!;
    private Session? _session;
    private int _offset;
    private string? _query;

    public ContactsView() => InitializeComponent();

    internal void Connect(InvoicingApi api, Func<Func<Task>, Task> run, Action<string> notice) =>
        (_api, _run, _notice) = (api, run, notice);

    internal async Task OpenAsync(Session session)
    {
        _session = session;
        NewContact.Visibility = session.CanEditDrafts ? Visibility.Visible : Visibility.Collapsed;
        await LoadPageAsync(0);
    }

    internal void Reset()
    {
        _session = null;
        _query = null;
        _offset = 0;
        SearchBox.Clear();
        TypeFilter.SelectedIndex = ScopeFilter.SelectedIndex = 0;
        CardsMode.IsChecked = true;
        CardsItems.ItemsSource = ContactsGrid.ItemsSource = null;
        PageText.Text = "";
        PreviousButton.IsEnabled = NextButton.IsEnabled = false;
        EmptyText.Visibility = Visibility.Collapsed;
    }

    private async Task LoadPageAsync(int offset)
    {
        var type = TypeFilter.SelectedItem is ComboBoxItem { Content: string value } && TypeFilter.SelectedIndex > 0 ? value : null;
        var archived = ScopeFilter.SelectedIndex == 1;
        var page = await _api.ListContactsAsync(offset, _query, type, archived);
        if (page.Items.Length == 0 && offset > 0)
        {
            offset = 0;
            page = await _api.ListContactsAsync(offset, _query, type, archived);
        }
        _offset = offset;
        CardsItems.ItemsSource = ContactsGrid.ItemsSource = page.Items;
        PreviousButton.IsEnabled = offset > 0;
        NextButton.IsEnabled = page.HasMore;
        EmptyText.Text = archived ? "No archived contacts found."
            : _query is null && type is null ? "Add your first contact to get started." : "No contacts match your search.";
        EmptyText.Visibility = page.Items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageText.Text = page.Items.Length == 0 ? "" : $"Showing {offset + 1}–{offset + page.Items.Length}";
        Cards.ScrollToTop();
    }

    private Task SearchAsync()
    {
        _query = DraftLine.Clean(SearchBox.Text);
        return _run(() => LoadPageAsync(0));
    }

    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();
    private async void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        await SearchAsync();
    }

    private async void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_session is not null && IsVisible)
            await SearchAsync();
    }

    private async void Previous_Click(object sender, RoutedEventArgs e) => await _run(() => LoadPageAsync(_offset - PageSize));
    private async void Next_Click(object sender, RoutedEventArgs e) => await _run(() => LoadPageAsync(_offset + PageSize));
    private async void New_Click(object sender, RoutedEventArgs e) => await OpenEditorAsync(null);
    private async void Card_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ContactSummary contact })
            await OpenEditorAsync(contact.Id);
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (ContactsGrid.SelectedItem is ContactSummary contact)
            await OpenEditorAsync(contact.Id);
    }

    private async void Grid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject element
            && ItemsControl.ContainerFromElement(ContactsGrid, element) is DataGridRow { Item: ContactSummary contact })
            await OpenEditorAsync(contact.Id);
    }

    private async void Grid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || ContactsGrid.SelectedItem is not ContactSummary contact)
            return;
        e.Handled = true;
        await OpenEditorAsync(contact.Id);
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => OpenButton.IsEnabled = ContactsGrid.SelectedItem is not null;

    private void Layout_Changed(object sender, RoutedEventArgs e)
    {
        if (Cards is null || List is null)
            return;
        var cards = CardsMode.IsChecked == true;
        Cards.Visibility = cards ? Visibility.Visible : Visibility.Collapsed;
        List.Visibility = OpenButton.Visibility = cards ? Visibility.Collapsed : Visibility.Visible;
    }

    private Task OpenEditorAsync(Guid? id) => _run(async () =>
    {
        if (_session is not { } session || Window.GetWindow(this) is not { } owner)
            return;
        var entry = id is { } key ? await _api.GetContactAsync(key) : null;
        if (entry is null && !session.CanEditDrafts)
            return;
        if (ContactEditor.Show(owner, _api, entry, session.CanEditDrafts))
        {
            if (entry is null)
            {
                _query = null;
                SearchBox.Clear();
                TypeFilter.SelectedIndex = ScopeFilter.SelectedIndex = 0;
            }
            await LoadPageAsync(entry is null ? 0 : _offset);
            _notice("Contacts refreshed.");
        }
    });
}
