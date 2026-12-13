using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace FbrInvoicing.Desktop;

internal static class TodoDialogs
{
    public static void Edit(Window owner, TodoFields current, IReadOnlyList<TodoStage> stages,
        TodoAttachment[] attachments, bool isNew, Func<TodoFields, TodoUpload[], Guid[], Task> save,
        Func<Guid, Task<byte[]>> download)
    {
        var (dialog, panel) = AdminDialogs.CreateDialog(owner, isNew ? "New task" : "Edit task", 730);
        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.13, GridUnitType.Star) });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        var fields = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
        form.Children.Add(fields);
        var files = new TodoFilesEditor(owner, dialog, attachments, download);
        Grid.SetColumn(files.View, 1);
        form.Children.Add(files.View);
        panel.Children.Add(form);

        var title = AdminDialogs.AddText(fields, owner, "Title", 160, current.Title);
        var stage = new ComboBox
        {
            Style = (Style)owner.FindResource("Select"), ItemsSource = stages, DisplayMemberPath = nameof(TodoStage.Name),
            SelectedValuePath = nameof(TodoStage.Key), SelectedValue = current.Stage
        };
        AdminDialogs.AddField(fields, owner, "Board column", stage);
        var date = new DatePicker { Style = (Style)owner.FindResource("InvoiceDate"), SelectedDate = current.DueDate?.ToDateTime(TimeOnly.MinValue) };
        var invalidDate = false;
        date.DateValidationError += (_, e) =>
        {
            e.ThrowException = false;
            invalidDate = true;
        };
        date.SelectedDateChanged += (_, _) => invalidDate = false;
        date.PreviewKeyDown += (_, _) => invalidDate = false;
        AdminDialogs.AddField(fields, owner, "Due date", date);
        var tags = AdminDialogs.AddText(fields, owner, "Tags", 250, current.Tags);
        var notes = AdminDialogs.AddText(fields, owner, "Notes", 4000, current.Notes);
        notes.AcceptsReturn = true;
        notes.TextWrapping = TextWrapping.Wrap;
        notes.VerticalContentAlignment = VerticalAlignment.Top;
        notes.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        notes.Padding = new Thickness(12, 7, 12, 7);
        notes.Height = 74;
        var priority = new CheckBox { IsChecked = current.HighPriority, Content = "High priority", Margin = new Thickness(0, 3, 0, 8) };
        var archived = new CheckBox { IsChecked = current.Archived, Content = "Archived" };
        fields.Children.Add(priority);
        if (!isNew)
            fields.Children.Add(archived);

        AdminDialogs.AddAsyncActions(panel, owner, dialog, "Save task", async () =>
        {
            if (DraftLine.Clean(title.Text) is not { } cleanTitle || stage.SelectedValue is not string key)
                return "Enter a title and choose a board column.";
            if (invalidDate)
                return "Enter a valid due date or leave it blank.";
            var input = new TodoFields(cleanTitle, DraftLine.Clean(notes.Text), DraftLine.Clean(tags.Text),
                date.SelectedDate is { } due ? DateOnly.FromDateTime(due) : null, key, priority.IsChecked == true, archived.IsChecked == true);
            try
            {
                var uploads = await files.ReadUploadsAsync();
                await save(input, uploads, files.RemovedIds());
                return null;
            }
            catch (Exception error) when (MainWindow.IsConnectionOrApiError(error) || error is IOException or UnauthorizedAccessException)
            {
                return TodoFilesEditor.Explain(error);
            }
        });
        dialog.Loaded += (_, _) => title.Focus();
        dialog.ShowDialog();
    }

    public static string? AddStage(Window owner)
    {
        var (dialog, panel) = AdminDialogs.CreateDialog(owner, "Add board column");
        panel.Children.Add(new TextBlock
        {
            Text = "Give the column a name, such as Waiting for approval. It will appear on your board.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        var name = AdminDialogs.AddText(panel, owner, "Column name", 48);
        AdminDialogs.AddActions(panel, owner, dialog, "Add column", () =>
            string.IsNullOrWhiteSpace(name.Text) ? "Enter a column name." : null);
        dialog.Loaded += (_, _) => name.Focus();
        return dialog.ShowDialog() == true ? name.Text.Trim() : null;
    }
}
