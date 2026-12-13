# FBR Invoicing for Windows

The local test app uses your User ID and password to open its assigned company.

## Start the local demo

With the .NET 10 SDK, PowerShell 7.4 or newer, and the native PostgreSQL Windows binaries, run from the repository root:

```powershell
pwsh -File desktop/Start-LocalDemo.ps1
```

The launcher finds the PostgreSQL binaries under `%LOCALAPPDATA%\FbrInvoicing\PostgreSQL\bin` or on your PATH. To use a different installation, pass `-PostgresBin 'C:\Program Files\PostgreSQL\17\bin'`. The demo services listen only on localhost. Test invoice records, PostgreSQL data, and logs stay under `%LOCALAPPDATA%\FbrInvoicing\Demo`. Close the desktop when done. The next launch reuses the local services and data.

| User ID | View |
| --- | --- |
| `DEV-ALPHA` | Open Demo Company Alpha. Create, save, edit, and confirm an invoice locally. |
| `DEV-BETA` | Open Demo Company Beta and see its own draft list. |
| `DEV-REVIEWER` | Open Demo Company Alpha and review saved drafts. |
| `DEV-ADMIN` | Create companies and local users, or change account status. |

All four use the local test password `InvoiceDemo-26!`.

## Organize tasks and navigate

Open **To-do** in the sidebar, then choose **Board**, **List**, or **Activity**. Create a task with a title, board column, due date, priority, tags, and notes. **Add column** adds a custom column to your board. Move a task with its column field or drag its card on the Board.

Choose **Edit** on a task to update it or manage its attachments. **Attach files** works when creating or editing a task, and **Save task** uploads the files. Open a saved task to save a copy of an attachment. Each task can hold 10 files, up to 10 MB each and 20 MB in one save. **Delete** moves a task to **Trash**. Select it there and choose **Restore task** to bring back the task and its attachments.

**Invoicing** contains customer options and reports. **Discuss** is a company-only message feed. Contacts and Products use recent invoice data. FBR reports summarize locally confirmed invoices for review. Credit Notes, Payments, and Vendors have menu entries for their pending workflows.

## Create a sales invoice

1. Choose **New invoice**. Enter the customer, reference, invoice date, and payment terms. **Find customer** searches the company's recent saved invoices by name or tax ID.
2. In **Invoice lines**, add a product or reuse one from **Catalog**. Each product has an HS code, sale type, UOM, FBR quantity, unit price, discount, and manually entered sales tax rate. Add sections and notes to organize the product lines.
3. In **Other info**, enter the PO number, delivery challan, GRN, make, vehicle number, advance tax, and terms and conditions as needed.
4. In **FBR**, enter the customer's tax ID, registration type, province, and address. Save the draft. **Confirm locally** locks the saved invoice for editing after its product classification and tax-rate fields are filled.

For a test, use quantity 2, unit price 150, discount 25, and sales tax rate 18. The totals should be PKR 275.00 before sales tax and PKR 324.50 including sales tax. The editor displays advance tax separately. This is a test of the calculation using entered values.

The demo uses local sign-in and data. Azure access, official tax rate validation, FBR submission, and FBR invoice numbers are pending integration.
