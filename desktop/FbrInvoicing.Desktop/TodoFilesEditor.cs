using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace FbrInvoicing.Desktop;

internal sealed class TodoFilesEditor
{
    private readonly Window _dialog;
    private readonly TodoAttachment[] _saved;
    private readonly Func<Guid, Task<byte[]>> _download;
    private readonly ObservableCollection<FileChoice> _files;
    private readonly ListBox _list;
    private readonly TextBlock _status;
    private readonly Button _remove;
    private readonly Button _downloadButton;

    public FrameworkElement View { get; }

    public TodoFilesEditor(Window owner, Window dialog, TodoAttachment[] saved, Func<Guid, Task<byte[]>> download)
    {
        (_dialog, _saved, _download) = (dialog, saved, download);
        _files = new(saved.Select(file => new FileChoice(file.Id, file.FileName, file.Size, null)));
        var panel = new StackPanel();
        View = new Border
        {
            Style = (Style)owner.FindResource("Card"), Padding = new Thickness(13), Child = panel,
            VerticalAlignment = VerticalAlignment.Top
        };
        panel.Children.Add(new TextBlock { Text = "Attachments", Style = (Style)owner.FindResource("SectionTitle") });
        panel.Children.Add(new TextBlock
        {
            Text = "Up to 10 files per task, 10 MB per file and 20 MB per save.", Foreground = (Brush)owner.FindResource("Muted"),
            Margin = new Thickness(0, 5, 0, 10), TextWrapping = TextWrapping.Wrap
        });
        var attach = new Button { Content = "Attach files", Style = (Style)owner.FindResource("Quiet"), HorizontalAlignment = HorizontalAlignment.Left };
        attach.Click += Attach_Click;
        panel.Children.Add(attach);
        _list = new ListBox
        {
            ItemsSource = _files, DisplayMemberPath = nameof(FileChoice.Label), Height = 158,
            Margin = new Thickness(0, 10, 0, 8), BorderBrush = (Brush)owner.FindResource("Line")
        };
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(7, 5, 7, 5)));
        _list.ItemContainerStyle = itemStyle;
        AutomationProperties.SetName(_list, "Attached files");
        panel.Children.Add(_list);
        _status = new TextBlock { Foreground = (Brush)owner.FindResource("Muted"), TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        var actions = new WrapPanel();
        _downloadButton = new Button
        {
            Content = "Save copy", Style = (Style)owner.FindResource("Secondary"), IsEnabled = false, Margin = new Thickness(0, 0, 6, 4)
        };
        _downloadButton.Click += SaveCopy_Click;
        _remove = new Button
        {
            Content = "Remove", Style = (Style)owner.FindResource("Secondary"), IsEnabled = false, Margin = new Thickness(0, 0, 0, 4)
        };
        _remove.Click += (_, _) =>
        {
            if (_list.SelectedItem is FileChoice item)
                _files.Remove(item);
            _status.Text = "";
        };
        _list.SelectionChanged += (_, _) =>
        {
            _remove.IsEnabled = _list.SelectedItem is FileChoice;
            _downloadButton.IsEnabled = _list.SelectedItem is FileChoice { LocalPath: null };
        };
        actions.Children.Add(_downloadButton);
        actions.Children.Add(_remove);
        panel.Children.Add(actions);
        panel.Children.Add(_status);
    }

    public Guid[] RemovedIds() => _saved.Select(file => file.Id).Except(_files.Select(file => file.Id)).ToArray();

    public async Task<TodoUpload[]> ReadUploadsAsync()
    {
        var uploads = new List<TodoUpload>();
        long bytesRead = 0;
        foreach (var file in _files)
        {
            if (file.LocalPath is not { } path)
                continue;
            await using var stream = File.OpenRead(path);
            var length = stream.Length;
            if (length > TodoAttachmentLimits.FileBytes)
                throw new InvalidDataException($"{file.Name} exceeds the 10 MB file limit.");
            bytesRead += length;
            if (bytesRead > TodoAttachmentLimits.UploadBytes)
                throw new InvalidDataException("Attach up to 20 MB of new files per save.");
            var content = new byte[(int)length];
            await stream.ReadExactlyAsync(content);
            uploads.Add(new TodoUpload(file.Id, file.Name, content));
        }
        return uploads.ToArray();
    }

    private void Attach_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Choose task attachments", CheckFileExists = true, Multiselect = true };
        if (picker.ShowDialog(_dialog) != true)
            return;
        try
        {
            var pending = picker.FileNames.Where(path => !_files.Any(file => string.Equals(file.LocalPath, path, StringComparison.OrdinalIgnoreCase)))
                .Select(path =>
                {
                    var info = new FileInfo(path);
                    return new FileChoice(Guid.NewGuid(), info.Name, info.Length, path);
                }).ToArray();
            if (_files.Count + pending.Length > TodoAttachmentLimits.FileCount)
                throw new InvalidDataException("A task can hold up to 10 files.");
            if (pending.FirstOrDefault(file => file.Size > TodoAttachmentLimits.FileBytes) is { } large)
                throw new InvalidDataException($"{large.Name} exceeds the 10 MB file limit.");
            if (pending.Any(file => !TodoAttachmentLimits.IsValidName(file.Name)))
                throw new InvalidDataException("Choose files with valid names up to 200 characters.");
            if (_files.Concat(pending).Where(file => file.LocalPath is not null).Sum(file => file.Size) > TodoAttachmentLimits.UploadBytes)
                throw new InvalidDataException("Attach up to 20 MB of new files per save.");
            foreach (var file in pending)
                _files.Add(file);
            _status.Text = pending.Length == 0 ? "Those files are already selected." : "Files will upload when you save the task.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _status.Text = Explain(error);
        }
    }

    private async void SaveCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_list.SelectedItem is not FileChoice { LocalPath: null } selected)
            return;
        var destination = new SaveFileDialog { Title = "Save a copy of the attachment", FileName = selected.Name, OverwritePrompt = true };
        if (destination.ShowDialog(_dialog) != true)
            return;
        _dialog.IsEnabled = false;
        _status.Text = "Saving copy…";
        try
        {
            var data = await _download(selected.Id);
            var folder = Path.GetDirectoryName(destination.FileName)!;
            var temporary = Path.Combine(folder, $".todo-{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllBytesAsync(temporary, data);
                File.Move(temporary, destination.FileName, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            _status.Text = "Copy saved.";
        }
        catch (Exception error) when (MainWindow.IsConnectionOrApiError(error) || error is IOException or UnauthorizedAccessException)
        {
            _status.Text = Explain(error);
        }
        finally
        {
            _dialog.IsEnabled = true;
        }
    }

    internal static string Explain(Exception error) => error switch
    {
        InvalidDataException => error.Message,
        UnauthorizedAccessException => "Windows denied access to the selected file or folder.",
        IOException => "The file could not be read or saved. Check its location or choose another file.",
        _ => MainWindow.Explain(error)
    };

    private sealed record FileChoice(Guid Id, string Name, long Size, string? LocalPath)
    {
        public string Label => $"{Name} · {(Size < 1024 ? $"{Size} B" : $"{Size / 1024d:N1} KB")}";
    }
}
