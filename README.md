# Transport & Logistics Management · P00

Version 0.1.0 · Engineering foundation for review

This ASP.NET Core 10 source baseline verifies build, publish, and local startup before the product documentation. The browser status page reports host liveness and platform identity. The API exposes `GET /health/live` and `GET /api/v1/platform`.

## Run locally

Install the .NET 10 SDK. The baseline was verified with SDK 10.0.404. The SDK selection also allows compatible newer .NET 10 feature bands. From the extracted project root, run:

```sh
dotnet build Logistics.slnx -c Release
dotnet run --project src/Logistics.Web -c Release -- --urls http://127.0.0.1:5080
```

Open http://127.0.0.1:5080. In another terminal, use Python 3 to check the running host:

```sh
python3 scripts/smoke.py
```

The smoke check verifies liveness, metadata, the status page and its static assets, and the expected 404 for the future shipment route. Liveness measures the web process. A future persistence phase should define a separate readiness check.

Optional container recipe, run from the extracted project root:

```sh
docker build -t transport-logistics:p00 .
docker run --rm -p 127.0.0.1:5080:8080 transport-logistics:p00
```

## Scope and handoff

The foundation has one same-origin web host with plain HTML, CSS, and JavaScript. It uses no application database, credentials, third-party services, customer data, or business transactions. The status page is the sole browser workspace in P00.

The future product covers shipment intake, transport planning, dispatch, delivery, proof of delivery, exception handling, and freight reconciliation. The ERP or warehouse system is expected to supply shipment handover data. Customer-specific processes, tenancy, authorisation, persistence, and provider interfaces belong in the product and engineering design before implementation.

Review this exact source archive as P00. When it is accepted into a repository, record the commit and take a fresh Repomix snapshot of that commit for the next phase. Exclude build output, secrets, and customer data.

## Validation record

| Check | Observed result |
|---|---|
| SDK 10.0.404, Release restore and build | Passed with zero warnings and errors |
| Release publish and startup from published output | Passed |
| HTTP smoke checks against published output | Passed |
| JavaScript syntax and status success, failure, and retry with simulated responses | Passed |
| Live browser visual and accessibility review | Pending. Chromium could not start in the execution environment. |
| Container image build and runtime | Pending. A container engine was unavailable. |



## P01: scope access and transport master data

P01 adds PostgreSQL persistence, synthetic development sign-in, server-side access scope and the transport master data (sites, vehicles, drivers, operating hours). It does not add shipment intake, planning, dispatch, routing or finance. The P00 statement above that the foundation has no application database applies to P00 only.

### Prerequisites

.NET 10 SDK, Docker Desktop, Python 3. PostgreSQL runs in Docker for local work.

### Configuration

All settings come from environment variables. Copy `.env.example` to `.env` and replace the placeholder values. `.env` is ignored by git and must never be committed.

| Variable | Purpose |
|---|---|
| `POSTGRES_USER`, `POSTGRES_PASSWORD` | Credentials of the local Docker database |
| `ConnectionStrings__Default` | Connection string used by the application and by the tests |
| `JWT_SIGNING_KEY` | Signing key for development tokens. At least 32 characters. The host refuses to start without it. |
| `SEED_USER_PASSWORD` | Password given to the synthetic users when seeding (Development and Testing only) |

The local database listens on host port 5433 to avoid clashes with a locally installed PostgreSQL.

### Run locally

Load `.env` into the PowerShell window, start the database, apply the migrations, and run the host in Development:

```powershell
Get-Content .env | ForEach-Object { if ($_ -match '^\s*([^#=]+)=(.*)$') { Set-Item -Path "env:$($matches[1].Trim())" -Value $matches[2].Trim() } }
docker compose up -d
dotnet tool install --global dotnet-ef --version 10.0.0   # once per computer
dotnet ef database update --project src/Logistics.Core --startup-project src/Logistics.Web
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project src/Logistics.Web
```

On first start in Development the host seeds synthetic data when the database has no organizations. Migrations are explicit files in `src/Logistics.Core/Migrations`. The host never applies migrations itself.

### Synthetic identity (development and test only)

`POST /api/v1/auth/token` exists only when the environment is Development or Testing. It does not exist in Production. The identity is a replaceable stand-in built on standard ASP.NET Core JWT bearer validation and the ASP.NET Core password hasher. There is no custom cryptography.

The token carries only the user id. What a user may do is read from membership records in the database on every request, so revoking a membership or disabling an account takes effect on the next request.

Synthetic users, all with the password from `SEED_USER_PASSWORD`:

| User | Role | Scope |
|---|---|---|
| `admin.a` | Organization Administrator | DIST-A, all sites |
| `planner.north` | Planner/Dispatcher | DIST-A, NORTH-DC only |
| `driver.north` | Restricted Driver | DIST-A, NORTH-DC, own driver record only |
| `auditor.a` | Read-Only Auditor | DIST-A, all sites |
| `admin.b` | Organization Administrator | CARRIER-B, all sites |

The four roles are synthetic and provisional. The role question TL-OQ-01 is still open, and the permission table in `src/Logistics.Web/Api/Common.cs` (`Policy`) is the single place to change it.

### API

All routes below `/api/v1` except `/platform` and the token endpoint require a bearer token.

| Area | Routes |
|---|---|
| Identity | `GET /me` |
| Sites | `GET/POST /sites`, `GET/PATCH /sites/{id}`, `POST /sites/{id}/activate`, `POST /sites/{id}/deactivate` |
| Vehicles | `GET/POST /vehicles`, `GET /vehicles/export`, `GET/PATCH /vehicles/{id}`, `POST /vehicles/{id}/activate`, `POST /vehicles/{id}/deactivate` |
| Drivers | `GET/POST /drivers`, `GET /drivers/export`, `GET/PATCH /drivers/{id}`, `POST /drivers/{id}/activate`, `POST /drivers/{id}/deactivate` |
| Memberships | `GET/POST /memberships`, `POST /memberships/{id}/revoke` |
| Audit | `GET /audit-events` (read only) |

Response conventions:

| Status | Meaning |
|---|---|
| 401 | Not signed in, or the account is disabled |
| 403 | The record is in your scope but your role does not allow the action |
| 404 | The record is outside your scope or does not exist. Both look identical. |
| 409 | Stale `expectedVersion`, duplicate code, already in that state, or a rule conflict |
| 400 | Invalid input |

Organization and site scope is applied inside the database queries, so lists, counts and exports never read rows outside the caller's scope. Every change needs `expectedVersion`. Activating or deactivating needs a `reason`. Each change and its audit event are saved in one transaction, so a rejected write leaves no state and no audit event behind. Audit events are append-only: no route changes or deletes them. Readiness is `GET /health/ready` (checks the database). `GET /health/live` does not depend on the database.

### Test

Tests run against a real PostgreSQL database named `logistics_test` that is dropped and rebuilt from the migrations on every run. This also proves that a clean database can be migrated. The development database `logistics` is not touched. With `.env` loaded and the database running:

```powershell
python scripts/p01_v01.py
```

### Container

The P00 container recipe still works. The image needs the same environment variables, for example `docker run --rm -p 127.0.0.1:5080:8080 --env-file .env transport-logistics:p01`. In the container the environment is Production, so no token endpoint exists and no demo data is created.

### Upgrade path

A clean database migration is required and tested. Upgrading from a prior P00 database is not applicable, because P00 had no database.

### Known limits

- The synthetic identity is not a production sign-in and must be replaced before any real use.
- The role set and permissions are provisional until TL-OQ-01 is closed.
- There is no password reset, token refresh or user management beyond memberships.

## P02 — Canonical shipment intake (manual and CSV)

P02 adds one intake path for shipment requests. A request typed in by a person and a request read from a CSV file are turned into the same record and go through the same validator, the same access rules and the same decision logic. Every submission produces a receipt that says what happened to each shipment, so nothing is dropped silently.

### What it does

- **Identity.** A shipment is identified by organization + source connection + external shipment id. The database enforces this with a unique index, so a race cannot create demand twice.
- **Revisions.** `sourceRevision` is a whole number; higher is newer. Each applied revision is kept as an immutable history row with a SHA-256 fingerprint of its facts, the source message id, the receipt that applied it, who applied it, the reason and what changed. The original promise (window) and original quantity are never overwritten.
- **Decisions per shipment:** `Created`, `Revised`, `Replay` (same facts as an applied revision: returns the original receipt, creates nothing), `Conflict` (same revision, different facts: `DIVERGENT_REPLAY`, nothing changes), `Held` (older revision `STALE_REVISION`, shipment cancelled, source changes after physical activity started `IN_FLIGHT_AMENDMENT_REVIEW`, shipment of a site you cannot change), `MappingRequired` (unknown unit / site / time zone / local time without offset), `Invalid`.
- **Statuses.** `Draft` (no warehouse-ready time) and `ReadyForPlanning`. Authorized quantity is established; unplanned quantity equals authorized in this phase.
- **Review.** Items that need a person are listed with `reviewState` Open. `POST /api/v1/shipment-import-items/{id}/review` records the human decision (a note and the expected version). It records the decision; it does not change the shipment.
- **Same rules as P01.** Scope is applied inside queries, out-of-scope and missing look identical (404), `Policy.WriteRoles` submit, `Policy.ReadRoles` read, audit events are written in the same transaction as the change.

### Endpoints

| Method and path | Purpose |
|---|---|
| `POST /api/v1/shipments` | Manual request (JSON). Connection defaults to `MANUAL`. |
| `POST /api/v1/shipment-imports?connection=WH1&fileName=x.csv` | CSV file (raw `text/csv` body) |
| `GET /api/v1/shipments`, `/{id}`, `/{id}/revisions`, `/export` | Normalized shipments, history, CSV export |
| `GET /api/v1/shipment-imports`, `/{id}` | Receipts with a decision per shipment |
| `GET /api/v1/shipment-import-items`, `POST .../{id}/review` | Review queue and decision |

Status codes for a submission: 201 created, 200 revised or replay, 400 invalid or mapping required, 409 conflict or held, 413 file too large.

### CSV columns

`source_message_id, external_shipment_id, source_revision, origin_site, destination, warehouse_ready_at, window_start, window_end, time_zone, external_line_id, quantity, unit, change_reason` (the last column is optional). Row 1 is the header. Rows with the same shipment id and revision form one shipment; repeated header fields must match, otherwise the shipment is reported `Invalid` with the conflicting row. Times are RFC 3339 with an offset; quantities are text with up to 3 decimals.

### Limits and atomicity

Defaults: 262,144 bytes, 500 rows, 100 lines per shipment. Override with `Intake__MaxFileBytes`, `Intake__MaxRows`, `Intake__MaxLinesPerShipment`; invalid values stop the app at start. A whole-file problem (too large, too many rows, missing columns, broken quoting, not UTF-8) stores only a `Rejected` receipt. Otherwise every shipment is its own all-or-nothing decision (shipment, history, receipt item and audit event in one commit); the file as a whole is not all-or-nothing, and the receipt lists every outcome.

### Test

```powershell
python scripts/p02_v02.py
```

This runs all automated tests (P01 and P02) against the real PostgreSQL test database. With the host running in Development, `v02-requests.ps1` (kept in the evidence folder) records a fixed list of real HTTP requests.

### Upgrade path

`P02ShipmentIntake` is a new migration after `InitialAccessAndMasterData`. It only adds tables. A clean database and an upgrade of an existing P01 database both apply it.

### Known limits

- TL-OQ-02 (real source rules, revision ordering) is open. The connections `MANUAL`, `WH1`, `WH2` and the unit mappings are synthetic seed data (Development and Testing only); there is no API to maintain them yet. Revision order is the numeric value of `sourceRevision`.
- Destinations are free text; there is no destination master data yet.
- The review action records a decision only. Accepting a divergent revision requires the source to send a new revision. Amendments after physical pickup are P04.
- Source changes are applied by the single rule "a newer revision rewrites an eligible, not-yet-moved shipment". Removed lines are kept with quantity 0.
- Page-number paging, as in P01. No idempotency-key header: the natural identity (connection, shipment, revision, fingerprint) is the key.
