using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FbrInvoicing.Desktop;

public partial class TodoView : UserControl
{
    private const int TrashFilter = 4;
    private InvoicingApi _api = null!;
    private Func<Func<Task>, Task> _run = null!;
    private Action<string> _notice = null!;
    private TodoWorkspace? _workspace;
    private string _view = "board";
    private Point _dragStart;
    private Button? _dragButton;

    public TodoView() => InitializeComponent();

    internal void Connect(InvoicingApi api, Func<Func<Task>, Task> run, Action<string> notice) =>
        (_api, _run, _notice) = (api, run, notice);

    internal async Task OpenAsync(string view)
    {
        if (_view != view && FilterBox.SelectedIndex == TrashFilter)
            FilterBox.SelectedIndex = 0;
        _view = view;
        Render();
        await ReloadAsync();
    }

    internal void Reset()
    {
        _workspace = null;
        TaskGrid.ItemsSource = null;
        BoardColumns.ItemsSource = null;
        SearchBox.Clear();
        FilterBox.SelectedIndex = GroupBy.SelectedIndex = 0;
    }

    private async Task ReloadAsync()
    {
        _workspace = await _api.GetTodoAsync();
        Render();
    }

    private void Render()
    {
        var activity = _view == "activity";
        if (TaskGrid is null)
            return;
        var trash = FilterBox.SelectedIndex == TrashFilter;
        var list = _view == "list" || trash;
        Board.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
        List.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        GroupBy.Visibility = AddColumnButton.Visibility = activity || list ? Visibility.Collapsed : Visibility.Visible;
        EditSelected.Visibility = DeleteSelected.Visibility = NewTaskButton.Visibility = trash ? Visibility.Collapsed : Visibility.Visible;
        RestoreSelected.Visibility = trash ? Visibility.Visible : Visibility.Collapsed;
        ViewSubtitle.Text = trash ? "Restore deleted tasks and their attachments." : _view switch
        {
            "activity" => "See tasks by due date.",
            "list" => "Review and sort your tasks.",
            _ => "Organize your tasks in columns."
        };
        if (_workspace is not { } workspace)
            return;

        var query = SearchBox.Text.Trim();
        var stageNames = workspace.Stages.ToDictionary(stage => stage.Key, stage => stage.Name);
        var rows = workspace.Items.Where(item => Matches(item, query, FilterBox.SelectedIndex))
            .Select(item => new TodoRow(item, stageNames.GetValueOrDefault(item.Fields.Stage, "Inbox"))).ToArray();
        if (list)
        {
            TaskGrid.ItemsSource = rows;
            EmptyList.Text = trash ? "Trash is empty." : "No tasks match this view.";
            EmptyList.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            TaskCount.Text = rows.Length == 1 ? "1 task" : $"{rows.Length} tasks";
        }
        else if (activity)
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            BoardColumns.ItemsSource = new TodoColumn[]
            {
                new("Overdue", rows.Where(row => row.Entry.Fields.DueDate < today).ToArray()),
                new("Today", rows.Where(row => row.Entry.Fields.DueDate == today).ToArray()),
                new("Upcoming", rows.Where(row => row.Entry.Fields.DueDate > today).ToArray()),
                new("No due date", rows.Where(row => row.Entry.Fields.DueDate is null).ToArray())
            };
        }
        else if (GroupBy.SelectedIndex == 1)
        {
            BoardColumns.ItemsSource = new TodoColumn[]
            {
                new("High priority", rows.Where(row => row.Entry.Fields.HighPriority).ToArray()),
                new("Normal priority", rows.Where(row => !row.Entry.Fields.HighPriority).ToArray())
            };
        }
        else
        {
            BoardColumns.ItemsSource = workspace.Stages.Select(stage => new TodoColumn(stage.Name,
                rows.Where(row => row.Entry.Fields.Stage == stage.Key).ToArray(), stage.Key)).ToArray();
        }
    }

    private static bool Matches(TodoEntry entry, string query, int filter)
    {
        if ((entry.DeletedAt is not null) != (filter == TrashFilter))
            return false;
        var fields = entry.Fields;
        var isClosed = TodoStage.IsClosed(fields.Stage);
        var matchesStatus = filter switch
        {
            1 => !fields.Archived && isClosed,
            2 => fields.Archived,
            3 or TrashFilter => true,
            _ => !fields.Archived && !isClosed
        };
        return matchesStatus && (fields.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || fields.Tags?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true
            || fields.Notes?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => Render();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await _run(ReloadAsync);
    private void NewTask_Click(object sender, RoutedEventArgs e) => EditTask(null, "inbox");

    private void ColumnAdd_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string stage })
            EditTask(null, stage);
    }

    private void CardOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TodoEntry entry })
            EditTask(entry);
    }

    private void EditSelected_Click(object sender, RoutedEventArgs e)
    {
        if (TaskGrid.SelectedItem is TodoRow row)
            EditTask(row.Entry);
    }

    private void TaskGrid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            EditSelected_Click(sender, e);
        }
    }

    private void TaskGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(TaskGrid, source) is DataGridRow { Item: TodoRow row })
            EditTask(row.Entry);
    }

    private void TaskGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EditSelected is null)
            return;
        var selected = (TaskGrid.SelectedItem as TodoRow)?.Entry;
        EditSelected.IsEnabled = DeleteSelected.IsEnabled = selected is not null && selected.DeletedAt is null;
        RestoreSelected.IsEnabled = selected?.DeletedAt is not null;
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var entry = sender is Button { Tag: TodoEntry card } ? card : (TaskGrid.SelectedItem as TodoRow)?.Entry;
        if (entry is null || entry.DeletedAt is not null || Window.GetWindow(this) is not { } owner
            || !AdminDialogs.Confirm(owner, "Delete task", $"Move “{entry.Fields.Title}” to Trash? You can restore it later.",
                "Move to Trash"))
            return;
        await _run(async () =>
        {
            ApplySaved(await _api.DeleteTodoAsync(entry.Id, entry.Revision), reveal: false);
            _notice("Task moved to Trash.");
        });
    }

    private async void RestoreSelected_Click(object sender, RoutedEventArgs e)
    {
        if (TaskGrid.SelectedItem is not TodoRow { Entry: { DeletedAt: not null } entry })
            return;
        await _run(async () =>
        {
            ApplySaved(await _api.RestoreTodoAsync(entry.Id, entry.Revision), reveal: false);
            _notice("Task restored to its previous column.");
        });
    }

    private async void Complete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TodoEntry entry })
            await SaveAsync(entry.Id, entry.Revision, entry.Fields with { Stage = "done" }, reveal: false);
    }

    private void Card_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragButton = sender as Button;
    }

    private void Card_MouseMove(object sender, MouseEventArgs e)
    {
        if (_view != "board" || GroupBy.SelectedIndex != 0 || e.LeftButton != MouseButtonState.Pressed
            || sender is not Button { Tag: TodoEntry entry } button || button != _dragButton)
            return;
        var distance = e.GetPosition(this) - _dragStart;
        if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _dragButton = null;
        DragDrop.DoDragDrop(button, new DataObject(typeof(TodoEntry), entry), DragDropEffects.Move);
    }

    private void Column_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = sender is Border { Tag: string stage } && e.Data.GetData(typeof(TodoEntry)) is TodoEntry entry
            && entry.Fields.Stage != stage ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Column_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (sender is Border { Tag: string stage } && e.Data.GetData(typeof(TodoEntry)) is TodoEntry entry && entry.Fields.Stage != stage)
            await SaveAsync(entry.Id, entry.Revision, entry.Fields with { Stage = stage }, reveal: false);
    }

    private void EditTask(TodoEntry? current, string initial = "inbox")
    {
        if (current?.DeletedAt is not null || Window.GetWindow(this) is not { } owner || _workspace is not { } workspace)
            return;
        var model = current?.Fields ?? new TodoFields("", null, null, null, initial, false, false);
        var id = current?.Id ?? Guid.NewGuid();
        TodoDialogs.Edit(owner, model, workspace.Stages, current?.Attachments ?? [], current is null,
            async (fields, added, removed) =>
            {
                ApplySaved(await _api.SaveTodoAsync(id, current?.Revision ?? Guid.Empty, fields, added, removed), reveal: true);
                _notice(current is null ? "Task created." : "Task updated.");
            },
            file => _api.DownloadTodoAttachmentAsync(id, file));
    }

    private Task SaveAsync(Guid id, Guid revision, TodoFields fields, bool reveal) => _run(async () =>
        ApplySaved(await _api.SaveTodoAsync(id, revision, fields), reveal));

    private void ApplySaved(TodoEntry saved, bool reveal)
    {
        if (_workspace is { } current)
        {
            var rows = current.Items.Where(item => item.Id != saved.Id).Append(saved)
                .OrderByDescending(item => item.Fields.HighPriority).ThenBy(item => item.Fields.DueDate is null)
                .ThenBy(item => item.Fields.DueDate).ThenByDescending(item => item.UpdatedAt).ToArray();
            _workspace = current with { Items = rows };
            if (reveal && !Matches(saved, "", FilterBox.SelectedIndex))
                FilterBox.SelectedIndex = saved.Fields.Archived ? 2 : TodoStage.IsClosed(saved.Fields.Stage) ? 1 : 0;
            if (reveal && !Matches(saved, SearchBox.Text.Trim(), FilterBox.SelectedIndex))
                SearchBox.Clear();
            Render();
        }
    }

    private async void AddStage_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not { } owner || TodoDialogs.AddStage(owner) is not { } name)
            return;
        var id = Guid.NewGuid();
        await _run(async () =>
        {
            await _api.AddTodoStageAsync(id, name);
            await ReloadAsync();
        });
    }

    private sealed record TodoRow(TodoEntry Entry, string StageName)
    {
        public string DueLabel => Entry.Fields.DueDate?.ToString("dd MMM yyyy") ?? "—";
        public string PriorityLabel => Entry.Fields.HighPriority ? "High" : "Normal";
        public int FileCount => Entry.Attachments?.Length ?? 0;
        public bool HasFiles => FileCount > 0;
        public string FileLabel => FileCount == 1 ? "1 attachment" : $"{FileCount} attachments";
        public string CardDetail => (Entry.Fields.DueDate is null ? "" : $"Due {DueLabel} · ") + (Entry.Fields.Archived
            ? "Archived" : Entry.Fields.HighPriority ? "High priority" : StageName);
        public bool CanComplete => !Entry.Fields.Archived && !TodoStage.IsClosed(Entry.Fields.Stage);
    }

    private sealed record TodoColumn(string Name, TodoRow[] Rows, string? AddStage = null)
    {
        public string Heading => $"{Name}  ·  {Rows.Length}";
        public bool CanAdd => AddStage is not null && !TodoStage.IsClosed(AddStage);
        public bool CanMoveHere => AddStage is not null;
    }
}
