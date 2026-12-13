# FBR Invoicing for Windows

The local test app uses your User ID and password to open its assigned company.

## Sign in to the cloud service

The Windows installer connects to the Render invoicing API automatically. Your administrator assigns your company when creating your user ID. Sign in with that user ID and your password to open your company's workspace.

Invoices, contacts, tasks and attachments are stored through the cloud API. Existing local development archives remain in `%LOCALAPPDATA%\FbrInvoicing\Demo`. The cloud client starts with the records in the connected PostgreSQL database.

For isolated developer testing, `Start-LocalDemo.ps1` uses an explicitly compiled local development client and the local PostgreSQL service. See the [backend development instructions](../cloud/README.md).

## Update the Windows app

Click **Check for updates**. When a new version is available, the app shows download and verification progress. Setup updates the existing Windows installation and reopens it. Save any open draft and close other windows running from the installation first.

If you are using a folder copy, the updater uses the registered Windows installation when available. First-time in-app setup installs to the standard per-user location and asks once before starting. Saved demo data stays in the shared local data directory.

## Organize tasks and navigate

Open **To-do** in the sidebar, then choose **Board**, **List**, or **Activity**. Create a task with a title, board column, due date, priority, tags, and notes. **Add column** adds a custom column to your board. Move a task with its column field or drag its card on the Board.

Choose **Edit** on a task to update it or manage its attachments. **Attach files** works when creating or editing a task, and **Save task** uploads the files. Open a saved task to save a copy of an attachment. Each task can hold 10 files, up to 10 MB each and 20 MB in one save. **Delete** moves a task to **Trash**. Select it there and choose **Restore task** to bring back the task and its attachments.

**Invoicing** includes customer invoices, credit notes, bills, refunds, contact-linked payment registers, products, reports and configuration. Customers and vendors share the company's Contacts directory. **Discuss** is the general company message feed.

## Manage contacts

Open **Contacts** or **Invoicing → Customers**. Use **New contact** to add a company or individual. Enter a name and state or province, then use the tabs to add tax information, related contacts and addresses, sales and purchase preferences, invoicing preferences, and internal notes. Open a contact from Cards or List to edit it, view confirmed invoices, or archive it. Select **Archived** to find and restore an archived contact.

For a saved contact with an NTN or CNIC, **Tax & FBR** includes registration and STATL lookups. These work after the company's FBR credentials are configured on the API. **Invoiced** shows the value including sales tax for confirmed invoices linked to the contact.

## Create a sales invoice

1. Choose **New invoice** and **Select contact**. Search the active company directory by name or tax ID. Add missing customers in Contacts first. The billing address and registration details come from the selected record. Older unlinked drafts need a saved contact before saving or confirming.
2. Enter the invoice reference, date, payment terms, PO number, delivery challan, GRN, make and vehicle number as applicable. Amounts are in PKR.
3. In **Invoice lines**, add a product or choose one from **Catalog**. Enter HS code, sale type, UOM, FBR quantity, unit price, discount and sales tax. Add sections and notes as needed. Expand **Additional line fields** for SRO and item numbers, packing, brand, vehicle and tax metadata. Select **Columns** to display those details.
4. **Other info** holds payment, delivery, accounting and review details. Enter terms and advance tax below the tabs. The editor calculates a configured advance percentage on the pre-sales-tax value and shows it separately. Review the amount before saving.
5. **Save draft** enables **Activity** for company messages, notes, dated activities, followers and PDF or image attachments up to 3 MB. **Confirm locally** locks the document. The **FBR** tab offers a separate, explicit sandbox check on eligible sales. Only use synthetic test data.
6. **Configuration** offers named company mappings, archiving, offline defaults and credentialed FBR reference lookups. The [Pakistan Customs Tariff 2026–27](https://download1.fbr.gov.pk/Docs/20268251181330180Tariff-2026-27.pdf) supplies 7,609 extracted PCT codes and short descriptions where available. Descriptions may depend on the tariff heading. Check the official classification and current applicable rate before use. The initial 18% product setting is editable. No customs duty is used as a sales tax.
7. **Reporting** shows invoice analysis and locally confirmed sales. Select filters and **Apply** before exporting the displayed rows to Excel or using **Print / PDF** with a Windows PDF printer.

For a test, use quantity 2, unit price 150, discount 25, and sales tax rate 18. The totals should be PKR 275.00 before sales tax and PKR 324.50 including sales tax. The editor displays advance tax separately. This is a test of the calculation using entered values.

The desktop client uses cloud sign-in and PostgreSQL. Auto-post, special taxes and accounting preferences are stored for review. There is no scheduler, payment reconciliation, external email delivery, production filing or official invoice numbering. Calculated amounts cover the basic price, discount and sales tax model plus separate advance tax. See the [API setup](../cloud/README.md) for credentials and sandbox limits.
