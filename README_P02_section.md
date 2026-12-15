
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
