using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FbrInvoicing.Api;

internal enum AccountRole
{
    PlatformAdministrator,
    CompanyAdministrator,
    InvoiceOperator,
    Reviewer,
    Viewer
}

internal sealed class Company
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public required string Code { get; init; }
}

internal sealed class Account
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string UserId { get; init; }
    public required string DisplayName { get; init; }
    public Guid? CompanyId { get; init; }
    public Company? Company { get; init; }
    public required AccountRole Role { get; init; }
    public Guid? EntraObjectId { get; init; }
    public string? DevelopmentPasswordHash { get; set; }
    public string? HostedPasswordHash { get; set; }
    public int HostedPasswordFailures { get; set; }
    public DateTimeOffset? HostedLockedUntil { get; set; }
    public bool IsEnabled { get; set; } = true;
}

internal sealed class InvoiceDraft
{
    public required Guid CompanyId { get; init; }
    public required Guid Id { get; init; }
    public required string CreationFingerprint { get; init; }
    public Guid Revision { get; set; } = Guid.NewGuid();
    public required string BuyerName { get; set; }
    public string Register { get; set; } = "invoices";
    public bool Archived { get; set; }
    public Guid? BuyerContactId { get; set; }
    public required DateOnly InvoiceDate { get; set; }
    public string? CustomerReference { get; set; }
    public required string LinesJson { get; set; }
    public string? DetailsJson { get; set; }
    public decimal PreTaxTotal { get; set; }
    public decimal SalesTaxTotal { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    public Guid CreatedBy { get; init; }
    public Guid UpdatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class InvoicingDb(DbContextOptions<InvoicingDb> options) : DbContext(options)
{
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<InvoiceDraft> InvoiceDrafts => Set<InvoiceDraft>();
    public DbSet<PersonalTodoStage> TodoStages => Set<PersonalTodoStage>();
    public DbSet<PersonalTodo> TodoItems => Set<PersonalTodo>();
    public DbSet<TodoAttachmentRow> TodoAttachments => Set<TodoAttachmentRow>();
    public DbSet<CompanyMessage> CompanyMessages => Set<CompanyMessage>();
    public DbSet<InvoiceActivity> InvoiceActivities => Set<InvoiceActivity>();
    public DbSet<SandboxAttempt> SandboxAttempts => Set<SandboxAttempt>();
    public DbSet<InvoiceSetting> InvoiceSettings => Set<InvoiceSetting>();
    public DbSet<ContactRecord> Contacts => Set<ContactRecord>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        var company = model.Entity<Company>();
        company.Property(x => x.Name).HasMaxLength(160);
        company.Property(x => x.Code).HasMaxLength(32);
        company.HasIndex(x => x.Code).IsUnique().HasDatabaseName("uq_company_code");

        var account = model.Entity<Account>();
        account.Property(x => x.UserId).HasMaxLength(48);
        account.Property(x => x.DisplayName).HasMaxLength(120);
        account.Property(x => x.Role).HasConversion<string>().HasMaxLength(24);
        account.HasIndex(x => x.UserId).IsUnique().HasDatabaseName("uq_account_user_id");
        account.HasIndex(x => x.EntraObjectId).IsUnique().HasDatabaseName("uq_account_entra_object");
        account.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        account.ToTable(t => t.HasCheckConstraint("ck_account_company_role",
            """("Role" = 'PlatformAdministrator' AND "CompanyId" IS NULL) OR ("Role" <> 'PlatformAdministrator' AND "CompanyId" IS NOT NULL)"""));

        var draft = model.Entity<InvoiceDraft>();
        draft.HasKey(x => new { x.CompanyId, x.Id }).HasName("pk_invoice_draft");
        draft.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        draft.HasIndex(x => new { x.CompanyId, x.UpdatedAt });
        draft.Property(x => x.Revision).IsConcurrencyToken();
        draft.Property(x => x.BuyerName).HasMaxLength(160);
        draft.Property(x => x.CustomerReference).HasMaxLength(100);
        draft.Property(x => x.CreationFingerprint).HasMaxLength(64);
        draft.Property(x => x.LinesJson).HasColumnType("jsonb");
        draft.Property(x => x.DetailsJson).HasColumnType("jsonb");
        draft.Property(x => x.PreTaxTotal).HasPrecision(20, 2);
        draft.Property(x => x.SalesTaxTotal).HasPrecision(20, 2);
        draft.HasOne<ContactRecord>().WithMany().HasForeignKey(x => new { x.CompanyId, Id = x.BuyerContactId })
            .OnDelete(DeleteBehavior.Restrict);

        draft.Property(x => x.Register).HasMaxLength(16).HasDefaultValue("invoices");
        var activity = model.Entity<InvoiceActivity>();
        activity.HasKey(x => new { x.CompanyId, x.Id }).HasName("pk_invoice_activity");
        activity.HasOne<InvoiceDraft>().WithMany().HasForeignKey(x => new { x.CompanyId, x.InvoiceId }).OnDelete(DeleteBehavior.Restrict);
        activity.HasIndex(x => new { x.CompanyId, x.InvoiceId, x.Created });

        var attempt = model.Entity<SandboxAttempt>();
        attempt.HasKey(x => new { x.CompanyId, x.Id });
        attempt.HasOne<InvoiceDraft>().WithMany().HasForeignKey(x => new { x.CompanyId, x.InvoiceId }).OnDelete(DeleteBehavior.Restrict);
        attempt.HasIndex(x => new { x.CompanyId, x.InvoiceId, x.Created });

        var setting = model.Entity<InvoiceSetting>();
        setting.HasKey(x => new { x.CompanyId, x.Id }).HasName("pk_invoice_setting");
        setting.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        setting.HasIndex(x => new { x.CompanyId, x.Kind });
        setting.Property(x => x.Revision).IsConcurrencyToken();
        setting.Property(x => x.Data).HasColumnType("jsonb");
        var contact = model.Entity<ContactRecord>();
        contact.HasKey(x => new { x.CompanyId, x.Id }).HasName("pk_contact");
        contact.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        contact.HasIndex(x => new { x.CompanyId, x.Archived, x.Name, x.Id });
        contact.Property(x => x.Revision).IsConcurrencyToken();
        contact.Property(x => x.CreationFingerprint).HasMaxLength(64);
        contact.Property(x => x.Name).HasMaxLength(160);
        contact.Property(x => x.FieldsJson).HasColumnType("jsonb");
        contact.Property(x => x.FbrStatlStatus).HasMaxLength(80);
        contact.Property(x => x.FbrStatlStatusCode).HasMaxLength(24);

        var stage = model.Entity<PersonalTodoStage>();
        stage.HasKey(x => new { x.OwnerId, x.Id });
        stage.HasOne<Account>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        stage.Property(x => x.Name).HasMaxLength(48);
        stage.Property(x => x.NormalizedName).HasMaxLength(96);
        stage.HasIndex(x => new { x.OwnerId, x.NormalizedName }).IsUnique().HasDatabaseName("uq_todo_stage_name");

        var todo = model.Entity<PersonalTodo>();
        todo.HasKey(x => new { x.OwnerId, x.Id }).HasName("pk_personal_todo");
        todo.HasOne<Account>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        todo.Property(x => x.Title).HasMaxLength(160);
        todo.Property(x => x.Notes).HasMaxLength(4000);
        todo.Property(x => x.Tags).HasMaxLength(250);
        todo.Property(x => x.Stage).HasMaxLength(36);
        todo.Property(x => x.Revision).IsConcurrencyToken();

        var attachment = model.Entity<TodoAttachmentRow>();
        attachment.HasKey(x => new { x.OwnerId, x.TaskId, x.Id }).HasName("pk_todo_attachment");
        attachment.HasOne(x => x.Task).WithMany().HasForeignKey(x => new { x.OwnerId, Id = x.TaskId })
            .OnDelete(DeleteBehavior.Cascade);
        attachment.Property(x => x.FileName).HasMaxLength(TodoAttachmentLimits.NameLength);

        var message = model.Entity<CompanyMessage>();
        message.HasKey(x => new { x.CompanyId, x.Id }).HasName("pk_company_message");
        message.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        message.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Restrict);
        message.Property(x => x.Body).HasMaxLength(2000);
        message.HasIndex(x => new { x.CompanyId, x.SentAt });
    }

    public static string? UniqueConstraint(DbUpdateException error) =>
        error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } detail
            ? detail.ConstraintName
            : null;
}

internal sealed class PersonalTodoStage
{
    public required Guid OwnerId { get; init; }
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

internal sealed class PersonalTodo
{
    public required Guid OwnerId { get; init; }
    public required Guid Id { get; init; }
    public Guid Revision { get; set; } = Guid.NewGuid();
    public required string Title { get; set; }
    public string? Notes { get; set; }
    public string? Tags { get; set; }
    public DateOnly? DueDate { get; set; }
    public required string Stage { get; set; }
    public bool HighPriority { get; set; }
    public bool Archived { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class TodoAttachmentRow
{
    public required Guid OwnerId { get; init; }
    public required Guid TaskId { get; init; }
    public required Guid Id { get; init; }
    public PersonalTodo Task { get; init; } = null!;
    public string FileName { get; init; } = "";
    public int Size { get; init; }
    public byte[] Content { get; init; } = [];
}

internal sealed class CompanyMessage
{
    public required Guid CompanyId { get; init; }
    public required Guid Id { get; init; }
    public required Guid AuthorId { get; init; }
    public Account Author { get; init; } = null!;
    public required string Body { get; init; }
    public DateTimeOffset SentAt { get; init; }
}
