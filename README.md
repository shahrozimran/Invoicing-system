# FBR Invoicing

FBR Invoicing is a Windows desktop application for preparing sales invoices, managing personal tasks and attachments, and reviewing company invoice reports.

## Download and run the Windows demo

1. Download the Windows x64 setup file from [GitHub Releases](https://github.com/shahrozimran/Invoicing-system/releases).
2. Run the installer and open **FBR Invoicing** from the Start menu.
3. Sign in as `DEV-ALPHA` with `InvoiceDemo-26!`. The first sign-in starts the bundled demo service and initializes its database. `DEV-ADMIN` opens administration with the same demo password.

The installer includes the .NET desktop runtime, local API, and PostgreSQL binaries. Demo data is stored on the current Windows account under `%LOCALAPPDATA%\FbrInvoicing\Demo`. Existing demo data is reused when an update is installed. The installer is unsigned. The bundled demo runs on localhost. Shared Azure hosting, production desktop authentication, and live FBR submissions are pending.

## Updates

The app checks GitHub Releases when opened and periodically while it is running. **Check for updates** also runs a manual check. When a newer Windows installer is available, the update button offers to download it. Save your work and close the app before running the installer.

Every successful release workflow from a push to `main` publishes a version in the form `1.0.<run number>`. The workflow builds the installer, tests an installed copy against its bundled backend, and publishes the installer with its SHA-256 checksum.

## Development

- [Windows app and local development](desktop/README.md)
- [API, PostgreSQL, and the Azure deployment template](cloud/README.md)

The release build uses PowerShell, the .NET 10 SDK, and Inno Setup 6. Run `pwsh -File desktop/packaging/Build-WindowsRelease.ps1 -Version 1.0.0` to build an installer. Add `-Portable` to make a ZIP that can run after extraction.
