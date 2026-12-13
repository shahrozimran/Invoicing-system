# FBR Invoicing Cloud API

This is the first backend slice for the separate Windows invoicing app. It uses ASP.NET Core 10 and PostgreSQL. A local run uses ordinary Windows processes. The Azure deployment package targets the built-in .NET runtime in App Service.

## What works

- Globally unique, case-insensitive user IDs and one company per invoicing account.
- Platform and company administrator endpoints for creating companies, linking accounts, and changing account status.
- Session lookup that returns the user's company and role. Windows users go straight to that company after sign-in.
- Company-scoped invoice details, product lines and draft updates, with server-calculated values before and after the entered sales tax.
- A company contact register with photos, related contacts and addresses, tax and billing preferences, and confirmed invoice history. Create, edit and confirm require an active contact in the current company. The API rejects a mismatched buyer name or supplied registration and billing details.
- A company product catalog, configurable reference mappings and internal confirmation that locks the saved invoice.
- Personal To-do tasks and stages, company discussion, directories, and internal invoice reports. To-do records are scoped to the signed-in account.
- A request ID to avoid duplicate drafts if a create request is retried. Revision checks detect overlapping edits and preserve the first saved change.

The [Windows demo](../desktop/README.md) uses this API for local sign-in, company administration, and invoices. Production tax validation, issued invoice numbers, FBR submission and receipt storage are subsequent work. Cloud authentication accepts tokens from the configured Entra tenant and maps each token to an account. The production desktop sign-in flow still needs to be connected and verified with a real Entra tenant.

## Run on Windows

Use the .NET 10 SDK and a local [PostgreSQL installation](https://www.postgresql.org/download/windows/). Create a dedicated test database and a login that can create its schema. From this folder, set these values in a PowerShell session:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ConnectionStrings__Invoicing = Read-Host 'PostgreSQL connection string' -MaskInput
$env:DevelopmentLogin__Enabled = 'true'
$env:DevelopmentLogin__SeedPassword = Read-Host 'Local test password, 12 to 128 characters' -MaskInput
dotnet run --project FbrInvoicing.Api --no-launch-profile --urls http://127.0.0.1:5075
```

Use a loopback connection string such as `Host=127.0.0.1;Port=5432;Database=fbr_dev;Username=fbrdev;Password=YOUR_LOCAL_PASSWORD`. The development startup applies the migration and creates sample accounts `DEV-ADMIN`, `DEV-ALPHA`, `DEV-BETA`, and `DEV-REVIEWER`. Keep the same local test password when restarting with that database. The demo sign-in endpoint is development-only and takes requests from loopback.

## API entry points

| Method and path | Purpose |
| --- | --- |
| `GET /health/live` and `GET /health/ready` | Check the process and database schema availability |
| `POST /api/v1/development/sign-in` | Exchange a local test user ID and password for a development bearer token |
| `GET /api/v1/session` | Return the account, company, and role |
| `GET /api/v1/admin/companies` | List companies within the administrator's scope |
| `POST /api/v1/admin/companies` | Create a company as the platform administrator |
| `GET /api/v1/admin/accounts?companyId=...` | List accounts in a company the administrator can manage |
| `POST /api/v1/admin/accounts` | Bind an identity to one company and role |
| `PATCH /api/v1/admin/accounts/{id}/status` | Enable or disable an account within the administrator's scope |
| `GET /api/v1/invoices/drafts` | List the signed-in company's draft and confirmed invoice summaries |
| `GET /api/v1/invoices/drafts/{id}` | Open a draft and its current revision |
| `POST /api/v1/invoices/drafts` | Create a draft with a client-generated `requestId` and draft data |
| `PUT /api/v1/invoices/drafts/{id}` | Save changes with the last `expectedRevision`. HTTP 409 means the draft changed. |
| `POST /api/v1/invoices/drafts/{id}/confirm` | Confirm a saved draft internally and lock editing. Requires `expectedRevision`. |
| `GET /api/v1/invoices/lookups` | List active company contacts and sales products |
| `GET /api/v1/invoices/setup` and `PUT /api/v1/invoices/setup/{id}` | List and save company products, settings and payments using optimistic revisions |
| `POST /api/v1/invoices/references` | Request FBR reference choices using the company token |
| `PUT /api/v1/invoices/drafts/{id}/archive` | Archive or restore using the current revision |
| `GET /api/v1/invoices/drafts/{id}/feed` and `PUT /api/v1/invoices/drafts/{id}/feed/{key}` | Read or append invoice activity. GET on the keyed path retrieves a file as a JSON base64 string. |
| `GET /api/v1/invoices/drafts/{id}/sandbox` and `POST /api/v1/invoices/drafts/{id}/sandbox` | Latest sandbox check and count, or validate an eligible confirmed invoice using `expectedRevision` |
| `GET /api/v1/contacts` and `GET /api/v1/contacts/{id}` | Search active or archived contacts and open a contact with its confirmed invoice totals |
| `PUT /api/v1/contacts/{id}` | Create, update, archive, or restore a contact. For edits, send the last `expectedRevision`. |
| `POST /api/v1/contacts/{id}/fbr/registration` and `POST /api/v1/contacts/{id}/fbr/statl` | Refresh the saved contact's buyer registration type or STATL status. Requires `expectedRevision`. |
| `GET /api/v1/todo` | Read the signed-in user's tasks and stages |
| `PUT /api/v1/todo/items/{id}` | Save a task and attachment changes together using its expected revision |
| `DELETE /api/v1/todo/items/{id}` and `PUT /api/v1/todo/items/{id}/restore` | Move a task to Trash or restore it using its expected revision |
| `GET /api/v1/todo/items/{id}/attachments/{fileId}` | Download a file from a task owned by the signed-in account |
| `PUT /api/v1/todo/stages/{id}` | Create a personal stage |
| `GET /api/v1/workspace/reports/{kind}` | Read a company report or directory |
| `GET /api/v1/workspace/messages` and `PUT /api/v1/workspace/messages/{id}` | Read and post in the signed-in company's discussion |

In a second PowerShell session, set the same `DevelopmentLogin__SeedPassword` and run `python scripts/smoke.py`. The smoke check uses synthetic data and verifies company boundaries, permissions, parallel saves, duplicate create requests, and conflicting updates.

## Prepare the Azure release

Run `pwsh -File scripts/publish.ps1 -Version 0.1.0` to produce the ZIP under `artifacts/`. This versioned artifact can be promoted to Azure App Service. The production process expects `ConnectionStrings__Invoicing` and `Entra__Authority`, `Entra__TenantId`, `Entra__Audience` and `Entra__Scope`. Set the authority and audience from the API registration and grant the desktop client the corresponding delegated scope.

The [App Service template](azure/api.bicep) deploys only the API compute. It expects a private Azure Database for PostgreSQL, an App Service integration subnet, and a managed identity with access to a Key Vault connection-string secret. Keep staging and production separate. Use TLS for PostgreSQL and a runtime login restricted to the app schema.

For optional FBR contact lookups, set `FbrContactLookup__Companies__<company-guid>__BearerToken` on the API for each onboarded company. In Azure App Service, use a Key Vault reference for the setting and grant the app identity access to that secret. An explicit lookup sends the saved NTN or CNIC to the PRAL endpoint and stores the returned result. See sections 5.11 and 5.12 of the [FBR DI API technical specification](https://download1.fbr.gov.pk/Docs/20257301172130815TechnicalDocumentationforDIAPIV1.12.pdf#page=33).

Apply the database migration once from a host that can reach the private database, before starting the API. Supply a separate migration connection with schema permissions and run the published DLL with `--migrate`. To bind the first platform administrator, set `Entra__InitialAdminUserId` and `Entra__InitialAdminObjectId` for that one-time process and pass `--provision-initial-admin`. The object ID must be from the configured tenant. Subsequent cloud accounts are linked by object ID, with their password managed by the identity provider.

Use the [Azure App Service ZIP deployment flow](https://learn.microsoft.com/en-us/azure/app-service/deploy-zip) with the versioned package. Confirm readiness, delegated sign-in, and company boundaries in staging before promotion.

## Invoice reference data and test validation

Use the company-specific contact lookup token above to query FBR provinces, transaction types, HS descriptions and units, tax rates, schedules and serial numbers. Rates depend on the selected date, supplier province and transaction. Review a choice and save its company mapping. The local tariff and editable rate choices are search aids.

Sandbox validation uses a separate configuration section. Supply `FbrSandbox__Companies__<company-guid>__` followed by each of `BearerToken`, `Scenario`, `SellerId`, `SellerName`, `Province` and `Address` in the API environment. Keep credentials out of the desktop, source tree and logs. Only use synthetic seller and buyer records. Eligible confirmed invoices contain standard-rate goods and basic pricing, with no additional taxes. The explicit check transmits the invoice to the sandbox validation endpoint and stores the request and response under the company. Only a valid response with every line accepted is shown as sandbox valid. See the [FBR technical specification, sections 4.2 and 5](https://download1.fbr.gov.pk/Docs/20257301172130815TechnicalDocumentationforDIAPIV1.12.pdf).

Before updating clients, migrate the backend. Old invoices remain readable. The API rejects new drafts from clients missing a contact ID. Keep this build on test data until the production authentication flow, tax rules, payment reconciliation and filing workflow have been verified.
