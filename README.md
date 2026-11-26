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
