using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace FbrInvoicing.Desktop;

internal sealed class InvoicingApi : IDisposable
{
    public const string CloudAddress = "https://fbr-invoicing-pilot.onrender.com/";
    private readonly HttpClient _http;
    public bool IsHosted { get; } = true;

    public InvoicingApi()
    {
#if LOCAL_DEVELOPMENT_CLIENT
        IsHosted = false;
#endif
        _http = new(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(IsHosted ? CloudAddress : "http://127.0.0.1:5075/"),
            Timeout = IsHosted ? TimeSpan.FromSeconds(90) : TimeSpan.FromSeconds(12)
        };
    }

    public async Task VerifyCloudAsync()
    {
        if (!IsHosted)
            throw new InvalidDataException("This is a local development build.");
        using var response = await _http.GetAsync("health/ready");
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
            throw new InvalidDataException("Cloud setup is still in progress. Try again after the database and first administrator are configured.");
        await EnsureSuccessAsync(response);
        var health = await response.Content.ReadFromJsonAsync<ServiceHealth>();
        if (health?.Status != "ready")
            throw new InvalidDataException("The cloud server did not return a ready status.");
    }

    private sealed record ServiceHealth(string Status);

    private string? _token;

    public async Task<Session> SignInAsync(string userId, string password)
    {
        SignOut();
        if (IsHosted)
            await VerifyCloudAsync();
        var token = await SendAsync<LoginResponse>(HttpMethod.Post, IsHosted ? "auth/sign-in" : "development/sign-in",
            new { userId, password }, authorize: false);
        if (string.IsNullOrWhiteSpace(token.AccessToken))
            throw new InvalidDataException("The server did not return a sign-in token.");
        _token = token.AccessToken;
        try
        {
            return await SendAsync<Session>(HttpMethod.Get, "session");
        }
        catch
        {
            SignOut();
            throw;
        }
    }

    public Task<DraftPage> ListDraftsAsync(int offset, string? query = null, string? status = null, Guid? contactId = null, string? register = "invoices", bool archived = false)
    {
        var path = $"invoices/drafts?limit=50&offset={offset}&archived={archived}";
        if (register is not null)
            path += $"&register={register}";
        if (query is not null)
            path += $"&q={Uri.EscapeDataString(query)}";
        if (status is not null)
            path += $"&status={Uri.EscapeDataString(status)}";
        if (contactId is { } id)
            path += $"&contactId={id}";
        return SendAsync<DraftPage>(HttpMethod.Get, path);
    }

    public Task<DraftDetails> GetDraftAsync(Guid id) =>
        SendAsync<DraftDetails>(HttpMethod.Get, $"invoices/drafts/{id}");

    public Task<DraftDetails> CreateDraftAsync(Guid requestId, DraftInput draft) =>
        SendAsync<DraftDetails>(HttpMethod.Post, "invoices/drafts", new { requestId, draft });

    public Task<DraftDetails> UpdateDraftAsync(Guid id, Guid expectedRevision, DraftInput draft) =>
        SendAsync<DraftDetails>(HttpMethod.Put, $"invoices/drafts/{id}", new { expectedRevision, draft });

    public Task<DraftDetails> ConfirmDraftAsync(Guid id, Guid expectedRevision) =>
        SendAsync<DraftDetails>(HttpMethod.Post, $"invoices/drafts/{id}/confirm", new { expectedRevision });

    public Task<InvoiceFeed> FeedAsync(Guid id) => SendAsync<InvoiceFeed>(HttpMethod.Get, $"invoices/drafts/{id}/feed");
    public Task<byte[]> InvoiceFileAsync(Guid id, Guid key) => SendAsync<byte[]>(HttpMethod.Get, $"invoices/drafts/{id}/feed/{key}");
    public Task<InvoiceFeed> PostAsync(Guid id, Guid key, InvoiceUpdate update) =>
        SendAsync<InvoiceFeed>(HttpMethod.Put, $"invoices/drafts/{id}/feed/{key}", update);

    public Task<SandboxHistory> HistoryAsync(Guid id) =>
        SendAsync<SandboxHistory>(HttpMethod.Get, $"invoices/drafts/{id}/sandbox");
    public Task<SandboxHistory> ValidateAsync(Guid id, Guid expectedRevision) =>
        SendAsync<SandboxHistory>(HttpMethod.Post, $"invoices/drafts/{id}/sandbox", new { expectedRevision });

    public Task<SetupEntry[]> SetupAsync() => SendAsync<SetupEntry[]>(HttpMethod.Get, "invoices/setup");
    public Task<SetupEntry> SaveSettingAsync(SetupEntry entry) =>
        SendAsync<SetupEntry>(HttpMethod.Put, $"invoices/setup/{entry.Id}", entry);
    public Task<ReferenceItem[]> ReferencesAsync(ReferenceRequest request) =>
        SendAsync<ReferenceItem[]>(HttpMethod.Post, "invoices/references", request);
    public Task<DraftDetails> ArchiveAsync(DraftSummary row) =>
        SendAsync<DraftDetails>(HttpMethod.Put, $"invoices/drafts/{row.Id}/archive",
            new { expectedRevision = row.Revision, archived = !row.Archived });

    public Task<ContactPage> ListContactsAsync(int offset = 0, string? query = null, string? type = null, bool archived = false)
    {
        var path = $"contacts?limit=48&offset={offset}&archived={archived}";
        if (query is not null)
            path += $"&q={Uri.EscapeDataString(query)}";
        if (type is not null)
            path += $"&type={Uri.EscapeDataString(type)}";
        return SendAsync<ContactPage>(HttpMethod.Get, path);
    }

    public Task<ContactEntry> GetContactAsync(Guid id) =>
        SendAsync<ContactEntry>(HttpMethod.Get, $"contacts/{id}");

    public Task<ContactEntry> SaveContactAsync(Guid id, ContactSave contact) =>
        SendAsync<ContactEntry>(HttpMethod.Put, $"contacts/{id}", contact);

    public Task<ContactEntry> LookupContactAsync(Guid id, Guid expectedRevision, string kind) =>
        SendAsync<ContactEntry>(HttpMethod.Post, $"contacts/{id}/fbr/{kind}", new { expectedRevision });

    public Task<TodoWorkspace> GetTodoAsync() => SendAsync<TodoWorkspace>(HttpMethod.Get, "todo?includeDeleted=true");

    public Task<TodoEntry> SaveTodoAsync(Guid id, Guid revision, TodoFields fields, TodoUpload[]? addFiles = null, Guid[]? removeFiles = null) =>
        SendAsync<TodoEntry>(HttpMethod.Put, $"todo/items/{id}", new TodoSave(revision, fields, addFiles, removeFiles));

    public Task<TodoEntry> DeleteTodoAsync(Guid id, Guid revision) =>
        SendAsync<TodoEntry>(HttpMethod.Delete, $"todo/items/{id}?expectedRevision={revision}");

    public Task<TodoEntry> RestoreTodoAsync(Guid id, Guid revision) =>
        SendAsync<TodoEntry>(HttpMethod.Put, $"todo/items/{id}/restore?expectedRevision={revision}");

    public async Task<byte[]> DownloadTodoAttachmentAsync(Guid task, Guid file)
    {
        using var request = CreateRequest(HttpMethod.Get, $"todo/items/{task}/attachments/{file}", authorize: true);
        using var response = await _http.SendAsync(request);
        await EnsureSuccessAsync(response);
        return await response.Content.ReadAsByteArrayAsync();
    }

    public Task<TodoStage> AddTodoStageAsync(Guid id, string name) =>
        SendAsync<TodoStage>(HttpMethod.Put, $"todo/stages/{id}", new { name });

    public Task<WorkspaceReport> GetWorkspaceReportAsync(string kind, string filters = "") =>
        SendAsync<WorkspaceReport>(HttpMethod.Get, $"workspace/reports/{Uri.EscapeDataString(kind)}{filters}");

    public Task<WorkspaceMessage[]> GetWorkspaceMessagesAsync() =>
        SendAsync<WorkspaceMessage[]>(HttpMethod.Get, "workspace/messages");

    public Task<WorkspaceMessage> SendWorkspaceMessageAsync(Guid id, string body) =>
        SendAsync<WorkspaceMessage>(HttpMethod.Put, $"workspace/messages/{id}", new { body });

    public Task<CompanySummary[]> ListCompaniesAsync() =>
        SendAsync<CompanySummary[]>(HttpMethod.Get, "admin/companies");

    public Task<CompanySummary> CreateCompanyAsync(string code, string name) =>
        SendAsync<CompanySummary>(HttpMethod.Post, "admin/companies", new { code, name });

    public Task<Session[]> ListAccountsAsync(Guid companyId) =>
        SendAsync<Session[]>(HttpMethod.Get, $"admin/accounts?companyId={companyId}");

    public Task<Session> CreateAccountAsync(Guid companyId, string userId, string displayName, string role, string password) =>
        SendAsync<Session>(HttpMethod.Post, "admin/accounts",
            new { companyId, userId, displayName, role, password = IsHosted ? password : null, developmentPassword = IsHosted ? null : password });

    public Task<Session> SetAccountStatusAsync(Guid id, bool isEnabled) =>
        SendAsync<Session>(HttpMethod.Patch, $"admin/accounts/{id}/status", new { isEnabled });

    public void SignOut() => _token = null;

    public void Dispose() => _http.Dispose();

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body = null, bool authorize = true)
    {
        using var request = CreateRequest(method, path, authorize);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        using var response = await _http.SendAsync(request);
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<T>()
            ?? throw new InvalidDataException("The server returned an empty response.");
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path, bool authorize)
    {
        var request = new HttpRequestMessage(method, $"api/v1/{path}");
        if (authorize && _token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            ApiError? error = null;
            if (response.Content.Headers.ContentType?.MediaType is "application/json" or "application/problem+json")
            {
                try { error = await response.Content.ReadFromJsonAsync<ApiError>(); }
                catch (JsonException) { }
            }
            throw new ApiException(response.StatusCode, error?.Error ?? error?.Title ?? ErrorMessage(response.StatusCode));
        }
    }

    private static string ErrorMessage(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => "Check your User ID and password, or sign in again.",
        HttpStatusCode.Forbidden => "This account does not have access to that action.",
        HttpStatusCode.NotFound => "The requested record was not found.",
        _ => $"The server could not complete the request. HTTP {(int)status}."
    };

    private sealed record LoginResponse(string AccessToken);
    private sealed record ApiError(string? Error, string? Title);
}

internal sealed class ApiException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

internal sealed record CompanySummary(Guid Id, string Code, string Name)
{
    public string Label => $"{Name} ({Code})";
}

internal sealed record Session(Guid Id, string UserId, string DisplayName, string Role, bool IsEnabled, CompanySummary? Company)
{
    public bool CanEditDrafts => Role is "InvoiceOperator" or "CompanyAdministrator";
    public bool CanManageAccounts => Role is "PlatformAdministrator" or "CompanyAdministrator";
    public bool IsPlatformAdministrator => Role == "PlatformAdministrator";
    public string RoleLabel => Role switch
    {
        "PlatformAdministrator" => "Platform administrator",
        "CompanyAdministrator" => "Company administrator",
        "InvoiceOperator" => "Invoice operator",
        _ => Role
    };
    public string StatusLabel => IsEnabled ? "Enabled" : "Disabled";
}

internal sealed record DraftSummary(Guid Id, Guid Revision, string BuyerName, DateOnly InvoiceDate,
    string? CustomerReference, decimal PreTaxTotal, DateTimeOffset UpdatedAt, decimal SalesTaxTotal, DateTimeOffset? ConfirmedAt,
    string Register, bool Archived, string? PurchaseOrderNumber, string? DeliveryChallan, DateOnly? DueDate, decimal Discount, string FbrStatus)
{
    public string Number => Id.ToString("N")[..12].ToUpperInvariant();
    public decimal Total => PreTaxTotal + SalesTaxTotal;
    public string FbrNumber => "—";
    public string Status => ConfirmedAt is null ? "Draft" : "Confirmed";
}
internal sealed record DraftPage(DraftSummary[] Items, bool HasMore);
internal sealed record SandboxHistory(string Status, string Request, string Response, int Count);
internal sealed record DraftDetails(Guid Id, Guid CompanyId, Guid Revision, string BuyerName, DateOnly InvoiceDate,
    string? CustomerReference, decimal PreTaxTotal, DraftLine[] Lines, DateTimeOffset UpdatedAt,
    InvoiceDetails? Details, decimal SalesTaxTotal, DateTimeOffset? ConfirmedAt, Guid? BuyerContactId = null, string Register = "invoices", bool Archived = false);
