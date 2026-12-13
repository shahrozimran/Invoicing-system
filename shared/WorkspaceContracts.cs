namespace FbrInvoicing;

internal sealed record TodoStage(string Key, string Name)
{
    public static readonly TodoStage[] OpenStages =
        [new("inbox", "Inbox"), new("today", "Today"), new("week", "This Week"), new("month", "This Month"), new("later", "Later")];
    public static readonly TodoStage[] ClosedStages = [new("done", "Done"), new("cancelled", "Cancelled")];

    public static bool IsClosed(string? key) => key is "done" or "cancelled";
}

internal sealed record TodoFields(string Title, string? Notes, string? Tags, DateOnly? DueDate, string Stage, bool HighPriority, bool Archived);
internal sealed record TodoEntry(Guid Id, Guid Revision, TodoFields Fields, DateTimeOffset UpdatedAt,
    TodoAttachment[]? Attachments = null, DateTimeOffset? DeletedAt = null);
internal sealed record TodoWorkspace(TodoStage[] Stages, TodoEntry[] Items);
internal sealed record TodoSave(Guid ExpectedRevision, TodoFields Fields,
    TodoUpload[]? AddFiles = null, Guid[]? RemoveFiles = null);

internal sealed record TodoAttachment(Guid Id, string FileName, int Size);
internal sealed record TodoUpload(Guid Id, string FileName, byte[] Content);

internal static class TodoAttachmentLimits
{
    public const int FileCount = 10;
    public const int FileBytes = 10 * 1024 * 1024;
    public const int UploadBytes = 20 * 1024 * 1024;
    public const int NameLength = 200;

    public static bool IsValidName(string? name) =>
        name is { Length: > 0 and <= NameLength } && name == name.Trim()
        && !name.EndsWith('.') && !name.Any(character => char.IsControl(character) || "<>:\"/\\|?*".Contains(character));
}

internal sealed record WorkspaceReport(string[] Columns, string[][] Rows);
internal sealed record WorkspaceMessage(Guid Id, string Author, string Body, DateTimeOffset SentAt);
