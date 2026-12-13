using Microsoft.EntityFrameworkCore;

namespace FbrInvoicing.Api;

internal static class TodoEndpoints
{
    public static void MapTodo(this RouteGroupBuilder api)
    {
        var todo = api.MapGroup("/todo");
        todo.MapGet("", List);
        todo.MapPut("/items/{id:guid}", Save);
        todo.MapDelete("/items/{id:guid}", (Guid id, Guid expectedRevision, HttpContext http, InvoicingDb db, CancellationToken ct) =>
            ChangeDeletedState(id, expectedRevision, true, http, db, ct));
        todo.MapPut("/items/{id:guid}/restore", (Guid id, Guid expectedRevision, HttpContext http, InvoicingDb db, CancellationToken ct) =>
            ChangeDeletedState(id, expectedRevision, false, http, db, ct));
        todo.MapGet("/items/{id:guid}/attachments/{fileId:guid}", Download);
        todo.MapPut("/stages/{id:guid}", AddStage);
    }

    private static async Task<IResult> List(bool? includeDeleted, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var owner = http.GetAccount().Id;
        var savedStages = await db.TodoStages.AsNoTracking().Where(x => x.OwnerId == owner)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(ct);
        TodoStage[] stages = [.. TodoStage.OpenStages, .. savedStages.Select(x => new TodoStage(x.Id.ToString(), x.Name)), .. TodoStage.ClosedStages];
        var items = await db.TodoItems.AsNoTracking().Where(x => x.OwnerId == owner && (includeDeleted == true || x.DeletedAt == null))
            .OrderByDescending(x => x.HighPriority).ThenBy(x => x.DueDate == null).ThenBy(x => x.DueDate).ThenByDescending(x => x.UpdatedAt)
            .ToListAsync(ct);
        var files = await db.TodoAttachments.AsNoTracking()
            .Where(x => x.OwnerId == owner && (includeDeleted == true || x.Task.DeletedAt == null))
            .OrderBy(x => x.FileName).ThenBy(x => x.Id)
            .Select(x => new { x.TaskId, File = new TodoAttachment(x.Id, x.FileName, x.Size) })
            .ToListAsync(ct);
        var filesByTask = files.ToLookup(x => x.TaskId, x => x.File);
        return Results.Ok(new TodoWorkspace(stages, items.Select(item => View(item, filesByTask[item.Id].ToArray())).ToArray()));
    }

    private static async Task<IResult> Save(Guid id, TodoSave input, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var owner = http.GetAccount().Id;
        var title = DraftLine.Clean(input.Fields?.Title);
        var notes = DraftLine.Clean(input.Fields?.Notes);
        var tags = DraftLine.Clean(input.Fields?.Tags);
        if (id == Guid.Empty || input.Fields is not { } fields || title is null || title.Length > 160
            || notes?.Length > 4000 || tags?.Length > 250 || fields.DueDate == DateOnly.MinValue)
            return Results.BadRequest(new { error = "Enter a title and valid task details." });
        var uploads = input.AddFiles ?? [];
        var removals = (input.RemoveFiles ?? []).Distinct().ToArray();
        if (uploads.Length > TodoAttachmentLimits.FileCount || uploads.Any(file => file is null || file.Id == Guid.Empty
                || !TodoAttachmentLimits.IsValidName(file.FileName) || file.Content is null
                || file.Content.Length > TodoAttachmentLimits.FileBytes)
            || uploads.Select(file => file.Id).Distinct().Count() != uploads.Length
            || uploads.Sum(file => (long)file.Content.Length) > TodoAttachmentLimits.UploadBytes)
            return Results.BadRequest(new { error = "Attach up to 10 files per task, up to 10 MB each and 20 MB per save." });

        var stage = fields.Stage;
        if (!TodoStage.OpenStages.Any(x => x.Key == stage) && !TodoStage.IsClosed(stage)
            && (!Guid.TryParse(stage, out var stageId) || !await db.TodoStages.AnyAsync(x => x.OwnerId == owner && x.Id == stageId, ct)))
            return Results.BadRequest(new { error = "Choose one of your task stages." });
        if (Guid.TryParse(stage, out var personalStage))
            stage = personalStage.ToString();
        var normalized = fields with { Title = title, Notes = notes, Tags = tags, Stage = stage };

        var entry = await db.TodoItems.SingleOrDefaultAsync(x => x.OwnerId == owner && x.Id == id, ct);
        var files = entry is null ? [] : await ReadAttachments(db, owner, id, ct);
        if (entry is null)
        {
            if (input.ExpectedRevision != Guid.Empty)
                return Results.NotFound();
            entry = new PersonalTodo { OwnerId = owner, Id = id, Title = title, Stage = stage };
            db.TodoItems.Add(entry);
        }
        else if (entry.DeletedAt is not null)
        {
            return Results.Conflict(new { error = "Restore this task from Trash before editing it." });
        }
        else if (entry.Revision != input.ExpectedRevision)
        {
            return await RetryOrConflict(entry, input, normalized, files, db, ct);
        }
        if (removals.Any(fileId => !files.Any(file => file.Id == fileId))
            || uploads.Any(upload => files.Any(file => file.Id == upload.Id)))
            return Conflict();
        if (files.Length - removals.Length + uploads.Length > TodoAttachmentLimits.FileCount)
            return Results.BadRequest(new { error = "A task can hold up to 10 attachments." });

        foreach (var fileId in removals)
            db.TodoAttachments.Remove(new TodoAttachmentRow { OwnerId = owner, TaskId = id, Id = fileId });
        foreach (var upload in uploads)
            db.TodoAttachments.Add(new TodoAttachmentRow
            {
                OwnerId = owner, TaskId = id, Id = upload.Id, FileName = upload.FileName,
                Size = upload.Content.Length, Content = upload.Content
            });

        entry.Title = title;
        entry.Notes = notes;
        entry.Tags = tags;
        entry.DueDate = fields.DueDate;
        entry.Stage = stage;
        entry.HighPriority = fields.HighPriority;
        entry.Archived = fields.Archived;
        entry.UpdatedAt = DateTimeOffset.UtcNow;
        entry.Revision = Guid.NewGuid();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict();
        }
        catch (DbUpdateException exception) when (InvoicingDb.UniqueConstraint(exception) == "pk_todo_attachment")
        {
            return Conflict();
        }
        catch (DbUpdateException exception) when (InvoicingDb.UniqueConstraint(exception) == "pk_personal_todo")
        {
            var saved = await db.TodoItems.AsNoTracking().SingleAsync(x => x.OwnerId == owner && x.Id == id, ct);
            return await RetryOrConflict(saved, input, normalized, await ReadAttachments(db, owner, id, ct), db, ct);
        }
        var attachments = files.Where(file => !removals.Contains(file.Id))
            .Concat(uploads.Select(file => new TodoAttachment(file.Id, file.FileName, file.Content.Length)))
            .OrderBy(file => file.FileName, StringComparer.Ordinal).ThenBy(file => file.Id).ToArray();
        return Results.Ok(View(entry, attachments));
    }

    private static async Task<IResult> ChangeDeletedState(Guid id, Guid expectedRevision, bool deleted,
        HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var owner = http.GetAccount().Id;
        var entry = await db.TodoItems.SingleOrDefaultAsync(x => x.OwnerId == owner && x.Id == id, ct);
        if (entry is null)
            return Results.NotFound();
        if ((entry.DeletedAt is not null) != deleted)
        {
            if (entry.Revision != expectedRevision)
                return Conflict();
            var now = DateTimeOffset.UtcNow;
            entry.DeletedAt = deleted ? now : null;
            entry.UpdatedAt = now;
            entry.Revision = Guid.NewGuid();
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict();
            }
        }
        return Results.Ok(View(entry, await ReadAttachments(db, owner, id, ct)));
    }

    private static async Task<IResult> Download(Guid id, Guid fileId, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var owner = http.GetAccount().Id;
        var file = await db.TodoAttachments.AsNoTracking()
            .Where(x => x.OwnerId == owner && x.TaskId == id && x.Id == fileId && x.Task.DeletedAt == null)
            .Select(x => new { x.FileName, x.Content }).SingleOrDefaultAsync(ct);
        if (file is null)
            return Results.NotFound();
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(file.Content, "application/octet-stream", file.FileName);
    }

    private static Task<TodoAttachment[]> ReadAttachments(InvoicingDb db, Guid owner, Guid id, CancellationToken ct) =>
        db.TodoAttachments.AsNoTracking().Where(x => x.OwnerId == owner && x.TaskId == id)
            .OrderBy(x => x.FileName).ThenBy(x => x.Id)
            .Select(x => new TodoAttachment(x.Id, x.FileName, x.Size)).ToArrayAsync(ct);

    private static async Task<IResult> AddStage(Guid id, CreateStage input, HttpContext http, InvoicingDb db, CancellationToken ct)
    {
        var owner = http.GetAccount().Id;
        var name = DraftLine.Clean(input.Name);
        if (id == Guid.Empty || name is null || name.Length > 48)
            return Results.BadRequest(new { error = "Enter a stage name up to 48 characters." });
        if (TodoStage.OpenStages.Concat(TodoStage.ClosedStages).Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return Results.Conflict(new { error = "That stage name is already in use." });
        var existing = await db.TodoStages.AsNoTracking().FirstOrDefaultAsync(x => x.OwnerId == owner && x.Id == id, ct);
        if (existing is not null)
            return existing.Name == name ? Results.Ok(new TodoStage(id.ToString(), name)) : Conflict();
        db.TodoStages.Add(new PersonalTodoStage
        {
            OwnerId = owner, Id = id, Name = name, NormalizedName = name.ToUpperInvariant(), CreatedAt = DateTimeOffset.UtcNow
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (InvoicingDb.UniqueConstraint(exception) is "uq_todo_stage_name" or "PK_TodoStages")
        {
            var saved = await db.TodoStages.AsNoTracking().FirstOrDefaultAsync(x => x.OwnerId == owner && x.Id == id, ct);
            return saved?.Name == name ? Results.Ok(new TodoStage(id.ToString(), name))
                : Results.Conflict(new { error = "That stage name is already in use." });
        }
        return Results.Ok(new TodoStage(id.ToString(), name));
    }

    private static TodoEntry View(PersonalTodo row, TodoAttachment[] attachments) => new(row.Id, row.Revision,
        new TodoFields(row.Title, row.Notes, row.Tags, row.DueDate, row.Stage, row.HighPriority, row.Archived), row.UpdatedAt,
        attachments, row.DeletedAt);

    private static async Task<IResult> RetryOrConflict(PersonalTodo entry, TodoSave input, TodoFields normalized,
        TodoAttachment[] files, InvoicingDb db, CancellationToken ct)
    {
        var saved = View(entry, files);
        if (input.ExpectedRevision != Guid.Empty || saved.Fields != normalized || saved.DeletedAt is not null || input.RemoveFiles?.Length > 0)
            return Conflict();
        if (input.AddFiles is { Length: > 0 } uploads)
        {
            var ids = uploads.Select(file => file.Id).ToArray();
            var existing = await db.TodoAttachments.AsNoTracking()
                .Where(x => x.OwnerId == entry.OwnerId && x.TaskId == entry.Id && ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            if (uploads.Any(file => !existing.TryGetValue(file.Id, out var added) || added.FileName != file.FileName
                    || !added.Content.AsSpan().SequenceEqual(file.Content)))
                return Conflict();
        }
        return Results.Ok(saved);
    }

    private static IResult Conflict() => Results.Conflict(new { error = "The task changed. Refresh it before saving again." });

    private sealed record CreateStage(string? Name);
}
