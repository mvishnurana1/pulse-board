# PulseBoard

[![CI](https://github.com/mvishnurana1/pulserate/actions/workflows/ci.yml/badge.svg)](https://github.com/mvishnurana1/pulserate/actions/workflows/ci.yml)

A small uptime and status monitor: ASP.NET Core (.NET 10) modular monolith,
Azure Functions for scheduled checks, Angular frontend, orchestrated with Aspire.

## Layout
| Folder      | What lives there                                      |
|-------------|-------------------------------------------------------|
| `api/`      | ASP.NET Core host: controllers, SignalR, auth         |
| `modules/`  | Business modules (Domain, Application, Infrastructure, Contracts) |
| `pipeline/` | Azure Functions: thin triggers into module Application layers |
| `shared/`   | Shared kernel                                         |
| `webapp/`   | Angular app                                           |
| `aspire/`   | Local orchestration (AppHost, ServiceDefaults)        |
| `tests/`    | Cross-cutting tests (architecture rules)              |
| `docs/adr/` | Architecture decision records                         |
| `http/`     | Bruno API collection                                  |
| `infra/`    | Bicep / docker-compose                                |

## How it works
1. **Scheduling:** every 15 seconds a timer function claims the checks that are due and queues one
   message per check (Azure Storage queue).
2. **Checking:** a queue-triggered function calls the endpoint once (10 s timeout, no retries) and records
   the result. The check flips to *Down* only after its failure threshold is reached.
3. **Events:** the result, status change and domain events are saved in one transaction, with the events
   written to an outbox table ([ADR 3](docs/adr/0003-transactional-outbox.md)).
4. **Reacting:** the API publishes the outbox in-process. The Incidents module opens or resolves incidents,
   and a SignalR hub pushes live updates to the Angular dashboard.

## Run locally
Prerequisites: .NET 10 SDK, Docker Desktop (or Podman), Node.js LTS, Azure Functions Core Tools v4.

```powershell
dotnet tool restore
cd webapp; npm install; cd ..
dotnet run --project aspire/PulseBoard.AppHost
```

The Aspire dashboard starts Postgres, pgAdmin, Azurite, the API, the Functions app and the Angular dev
server. Open the dashboard at http://localhost:4200, and the API docs at `/scalar` on the API.

### Migrations
Each module has its own `DbContext`, schema and migration history:

```powershell
dotnet ef migrations add <Name> --context MonitoringDbContext -p modules/Monitoring/src/PulseBoard.Monitoring.Infrastructure -s api/src/PulseBoard.Api -o Persistence/Migrations
dotnet ef migrations add <Name> --context IncidentsDbContext -p modules/Incidents/src/PulseBoard.Incidents.Infrastructure -s api/src/PulseBoard.Api -o Persistence/Migrations
```

## Tests
```powershell
dotnet test PulseBoard.slnx              # needs Docker: integration tests start a real Postgres
cd webapp; npm test -- --watch=false
```

| Suite | What it covers |
|-------|----------------|
| `modules/*/tests` | Domain rules (thresholds, events, scheduling, incidents) and the SSRF address policy |
| `api/tests` | The real API and both modules against Postgres in Docker (Testcontainers): HTTP contracts, problem details, the outbox-to-incident flow, idempotency, scheduling |
| `tests/PulseBoard.Architecture.Tests` | Module and layer boundaries |
| `webapp` | Client state, live updates, formatting and stats (Vitest) |

CI runs all of it on every push and pull request, with warnings treated as errors.

## Public dashboard on the VPS

The [public dashboard](https://pulseboard.vishnurana.online/) displays a scheduled check for MoodFlicks. It runs every 60 seconds and marks the site down after three consecutive failures. Results and incidents come from live checks.

1. Set `PULSEBOARD_PUBLIC_DB_PASSWORD` in the root-owned `/etc/pulseboard/public-monitor.env` file with mode `0600`. Run `infra/public-demo/bootstrap.sql` with a privileged PostgreSQL connection and that variable exported to the `psql` process. The script provisions the dedicated `pulseboard_public` database and login role.
2. Apply the Monitoring and Incidents migrations to `pulseboard_public`. Run `infra/public-demo/seed.sql` connected as `pulseboard_public` to create the scheduled check. Re-running the seed preserves its status and history.
3. Deploy the updated Angular bundles and `infra/public-demo/compose.yaml` overlay. Install compiled frontend files with mode `0644` and directories with mode `0755` so Nginx can read the bundles. Publish `index.html` after the assets. Recreate the `worker` and `demo-api` services with that overlay. The private database and the previous `pulseboard_demo` database can remain in place during rollout.

## GitHub sign-in on the VPS

The [PulseBoard sign-in page](https://pulseboard.vishnurana.online/login) links guests to the public dashboard and offers GitHub sign-in for personal workspaces. Each GitHub account gets its own checks and incident history under `/admin/`. GitHub sign-in requires a registered OAuth app and the deployment steps below. Until then, the private workspace uses its existing password.

1. Register a GitHub OAuth app. Set its homepage to `https://pulseboard.vishnurana.online/` and its authorization callback to `https://pulseboard.vishnurana.online/admin/auth/callback`. Get your numeric account ID with `gh api user --jq .id` while signed in with GitHub CLI. [GitHub OAuth app setup](https://docs.github.com/en/apps/oauth-apps/building-oauth-apps/creating-an-oauth-app)
2. Set the variables below in a root-owned `/etc/pulseboard/oauth.env` with mode `0600`. Keep the client secret in that file. The numeric owner ID grants access to the checks created in the shared private workspace before GitHub sign-in. Additional `AdminAuth__LegacyOwnerIds__N` entries on the private API can grant access to that same history.

   ```dotenv
   PULSEBOARD_ADMIN_ORIGIN=https://pulseboard.vishnurana.online
   PULSEBOARD_GITHUB_CLIENT_ID=your_client_id
   PULSEBOARD_GITHUB_CLIENT_SECRET=your_client_secret
   PULSEBOARD_GITHUB_OWNER_ID=your_numeric_github_user_id
   ```

3. Apply the Monitoring and Incidents migrations to both the private and public databases before starting the updated services. Copy the Compose overlays to `/opt/pulseboard/public-monitor/` and recreate the private API with the OAuth override. The named volume stores the keys used to protect sessions across restarts.

   ```sh
   cd /opt/pulseboard
   docker compose --env-file /etc/pulseboard/compose.env \
     --env-file /etc/pulseboard/public-monitor.env --env-file /etc/pulseboard/oauth.env \
     -f compose.yaml -f public-monitor/compose.yaml -f public-monitor/compose.oauth.yaml \
     up -d --no-deps api
   ```

4. Install `infra/public-demo/nginx.oauth.conf` as the active PulseBoard site configuration. Retain a copy of `nginx.conf` for password-based rollback. Test with `nginx -t` before reloading Nginx. Open `/admin/` without a session and verify it redirects to `/login`. Select **Continue with GitHub** to test sign-in, then sign out. An anonymous request to `/admin/api/checks` should still return HTTP 401.

To roll back, restore the password-based Nginx site and reload it, then recreate the private API with the baseline and public-monitor Compose files. Personal checks stay private during password-only operation.

Personal workspaces support up to three checks per account, with intervals of at least one minute. The VPS has 20 personal check slots in total. After signing in, add a public HTTP or HTTPS address on the standard port. Addresses without a scheme use HTTPS. Personal checks block private and reserved addresses at connection time. They can follow one redirect to the same address with `www.` added and report the final status and total response time.

## Security notes
- **SSRF:** the prober refuses private, loopback, link-local and reserved addresses at connection time,
  redirects included ([ADR 4](docs/adr/0004-ssrf-protection.md)). To monitor internal services on purpose, set
  `Monitoring__Prober__AllowPrivateNetworks=true` on the Functions app.
- **Authentication** uses numeric GitHub account IDs to isolate each signed-in workspace. The public dashboard is read-only and uses a dedicated database.

## Design decisions
See [docs/adr](docs/adr).
