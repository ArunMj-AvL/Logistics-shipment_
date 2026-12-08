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
