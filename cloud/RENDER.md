# Render cloud pilot

Render builds the ASP.NET Core API from `cloud/render.Dockerfile`. The Docker build runs on Render. The Windows installer contains the desktop client and the .NET runtime. The client connects to Render over HTTPS.

## Render service

| Setting | Value |
| --- | --- |
| Source | `shahrozimran/Invoicing-system` |
| Branch | `codex/render-pilot` |
| Language | Docker |
| Dockerfile path | `./cloud/render.Dockerfile` |
| Root directory and Docker build context | Repository root |
| Compute | Free |
| Initial health check | `/health/live` |
| Environment variable | `HostedPilot__Enabled=true` |

The public service initially exposes health endpoints and a setup status. `/health/ready` returns HTTP 503 until database and administrator setup is complete. Use `/health/ready` for deployment health checks after checking connectivity.

## Private setup values

Configure a fresh Neon PostgreSQL database for the pilot. Enter these values in the Render service's Environment page. Keep connection strings and passwords out of Git and the desktop app.

- `HostedPilot__DatabaseUrl`. Paste Neon’s direct PostgreSQL URL. The API verifies the database TLS certificate and hostname.
- `HostedPilot__BootstrapUserId`. Choose the first administrator's unique user ID.
- `HostedPilot__BootstrapPassword`. Choose a unique password between 20 and 128 characters.

Startup applies database migrations and creates the first platform administrator. Once the sign-in works, remove the bootstrap password from Render. The application keeps the salted password hash in PostgreSQL. It uses separate credentials from the installed Windows demo and rejects a database that contains demo credentials. After restarts, pilot users may need to sign in again.

## Connect the Windows app

The standard Windows build uses the Render HTTPS address automatically. `--verify-cloud-service` checks readiness without signing in or writing any data. Existing local development archives stay on disk and are separate from the cloud database.

Sign in as platform administrator, create your company, and create each user with their own ID and password. The API reads the account's assigned company at sign-in and on authenticated requests.
