using Logistics.Core.Data;
using Logistics.Core.Domain;
using Logistics.Web.Access;
using Logistics.Web.Api;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Logistics.Web.Intake;

/// <summary>
/// Decides what happens to ONE shipment (a manual request or one CSV shipment group) and records the decision.
/// Every shipment is its own atomic decision: shipment, revision, receipt item and audit event are saved in one
/// SaveChanges, or not at all. Used by both intake paths.
/// </summary>
internal sealed class IntakeProcessor(LogisticsDbContext db, IntakeLimits limits)
{
    private SourceConnection _conn = null!;
    private AccessContext _actor = null!;
    private HttpContext _http = null!;
    private List<Guid> _writableIds = new();
    private Dictionary<string, Site> _sitesByCode = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<Guid, Site> _sitesById = new();
    private Dictionary<string, string> _units = new(StringComparer.OrdinalIgnoreCase);

    public async Task InitAsync(SourceConnection conn, AccessContext actor, HttpContext http, CancellationToken ct)
    {
        _conn = conn; _actor = actor; _http = http;
        _writableIds = actor.Grants
            .Where(g => g.OrganizationId == conn.OrganizationId && Policy.WriteRoles.Contains(g.Role))
            .SelectMany(g => g.SiteIds).Distinct().ToList();
        var sites = await db.Sites.AsNoTracking().Where(s => _writableIds.Contains(s.Id)).ToListAsync(ct);
        _sitesByCode = sites.ToDictionary(s => s.Code, StringComparer.OrdinalIgnoreCase);
        _sitesById = sites.ToDictionary(s => s.Id);
        _units = await db.UnitMappings.AsNoTracking().Where(m => m.ConnectionId == conn.Id)
            .ToDictionaryAsync(m => m.SourceUnit, m => m.BaseUnit, StringComparer.OrdinalIgnoreCase, ct);
    }

    /// <summary>Header-level problems found while grouping CSV rows. Nothing is applied.</summary>
    public async Task<ShipmentImportItem> RecordRejectedAsync(Guid importId, IntakeRequest req, string rows,
        List<Reason> reasons, CancellationToken ct)
    {
        var item = NewItem(importId, Trunc(req.ExternalShipmentId, 100), Trunc(req.SourceRevision, 40), rows,
            IntakeOutcome.Invalid, reasons, null, null, null, null, null);
        db.ShipmentImportItems.Add(item);
        Audit(item);
        await db.SaveChangesAsync(ct);
        return item;
    }

    public async Task<ShipmentImportItem> ProcessAsync(Guid importId, IntakeRequest req, string rows, int? headerRow, CancellationToken ct)
    {
        var v = IntakeValidator.Validate(req, _sitesByCode, _units, limits.MaxLinesPerShipment, headerRow);
        if (v.Value is null)
        {
            var bad = NewItem(importId, Trunc(req.ExternalShipmentId, 100), Trunc(req.SourceRevision, 40), rows,
                v.Outcome, v.Reasons, null, null, null, null, null);
            db.ShipmentImportItems.Add(bad);
            Audit(bad);
            await db.SaveChangesAsync(ct);
            return bad;
        }

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                var item = await DecideAsync(v.Value, importId, rows, ct);
                await db.SaveChangesAsync(ct);
                return item;
            }
            catch (Exception ex) when (ex is DbUpdateConcurrencyException
                or DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } })
            {
                // Another request got there first. Forget our unsaved work and decide again against the new state.
                db.ChangeTracker.Clear();
            }
        }

        var held = NewItem(importId, v.Value.ExternalShipmentId, v.Value.SourceRevision, rows, IntakeOutcome.Held,
            new List<Reason> { new("CONCURRENT_UPDATE", "externalShipmentId", "Another update was in progress. Submit again.", null) },
            null, null, null, v.Value.OriginSiteId, v.Value.Fingerprint);
        db.ShipmentImportItems.Add(held);
        Audit(held);
        await db.SaveChangesAsync(ct);
        return held;
    }

    private async Task<ShipmentImportItem> DecideAsync(Normalized n, Guid importId, string rows, CancellationToken ct)
    {
        var shipment = await db.Shipments.Include(s => s.Lines).FirstOrDefaultAsync(s =>
            s.OrganizationId == _conn.OrganizationId && s.ConnectionId == _conn.Id &&
            s.ExternalShipmentId == n.ExternalShipmentId, ct);

        if (shipment is null) return Create(n, importId, rows);

        // TL-G12: never answer from a shipment the caller may not change, and say nothing about it.
        if (!_writableIds.Contains(shipment.OriginSiteId))
            return Record(n, importId, rows, IntakeOutcome.Held,
                new Reason(ReasonCodes.ShipmentSiteNotPermitted, "originSiteRef", "This shipment belongs to a site you cannot change.", null),
                null, null, null);

        var same = await db.ShipmentRevisions.AsNoTracking()
            .FirstOrDefaultAsync(r => r.ShipmentId == shipment.Id && r.RevisionOrder == n.RevisionOrder, ct);
        if (same is not null)
        {
            if (same.PayloadFingerprint == n.Fingerprint)
                return Record(n, importId, rows, IntakeOutcome.Replay, null, shipment.Id, same.Id, same.ImportId);
            return Record(n, importId, rows, IntakeOutcome.Conflict,
                new Reason(ReasonCodes.DivergentReplay, "sourceRevision",
                    $"Revision {n.SourceRevision} was already accepted with different facts. The earlier decision stands; send a new revision to change it.", null),
                shipment.Id, same.Id, same.ImportId);
        }

        if (n.RevisionOrder < shipment.CurrentRevisionOrder)
            return Record(n, importId, rows, IntakeOutcome.Held,
                new Reason(ReasonCodes.StaleRevision, "sourceRevision",
                    $"Revision {n.SourceRevision} is older than the applied revision {shipment.CurrentSourceRevision}. Held for review.", null),
                shipment.Id, null, null);

        if (shipment.Status == ShipmentStatus.Cancelled)
            return Record(n, importId, rows, IntakeOutcome.Held,
                new Reason(ReasonCodes.ShipmentCancelled, "externalShipmentId", "The shipment is cancelled. Held for review.", null),
                shipment.Id, null, null);

        if (shipment.PhysicalActivityStarted)
            return Record(n, importId, rows, IntakeOutcome.Held,
                new Reason(ReasonCodes.InFlightAmendmentReview, "externalShipmentId",
                    "Physical movement has started. Changes need a decision record (a later phase).", null),
                shipment.Id, null, null);

        return Revise(shipment, n, importId, rows);
    }

    private ShipmentImportItem Create(Normalized n, Guid importId, string rows)
    {
        var s = new Shipment
        {
            OrganizationId = _conn.OrganizationId, ConnectionId = _conn.Id, ExternalShipmentId = n.ExternalShipmentId,
            OriginSiteId = n.OriginSiteId, DestinationRef = n.DestinationRef,
            Status = n.ReadyUtc is null ? ShipmentStatus.Draft : ShipmentStatus.ReadyForPlanning,
            CurrentSourceRevision = n.SourceRevision, CurrentRevisionOrder = n.RevisionOrder,
            WarehouseReadyAt = n.ReadyUtc, WindowStart = n.StartUtc, WindowEnd = n.EndUtc, WindowTimeZone = n.TimeZone,
            OriginalWindowStart = n.StartUtc, OriginalWindowEnd = n.EndUtc
        };
        foreach (var l in n.Lines)
            s.Lines.Add(new ShipmentLine
            {
                ShipmentId = s.Id, OrganizationId = s.OrganizationId, ExternalLineId = l.ExternalLineId,
                Quantity = l.Quantity, OriginalQuantity = l.Quantity, Unit = l.Unit
            });

        var rev = NewRevision(s, n, importId, null, new List<Change>());
        s.CurrentRevisionId = rev.Id;
        db.Shipments.Add(s);
        db.ShipmentRevisions.Add(rev);

        var item = NewItem(importId, n.ExternalShipmentId, n.SourceRevision, rows, IntakeOutcome.Created,
            new List<Reason>(), s.Id, rev.Id, null, n.OriginSiteId, n.Fingerprint);
        db.ShipmentImportItems.Add(item);
        AuditWriter.Add(db, _actor, _http, "shipment.create", "Shipment", s.Id, s.Version, s.OrganizationId, s.OriginSiteId, n.ChangeReason);
        return item;
    }

    private ShipmentImportItem Revise(Shipment s, Normalized n, Guid importId, string rows)
    {
        var changes = new List<Change>();
        void Chg(string field, string? before, string? after) { if (before != after) changes.Add(new Change(field, before, after)); }
        static string? T(DateTimeOffset? t) => t?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");

        Chg("originSite", _sitesById.TryGetValue(s.OriginSiteId, out var old) ? old.Code : s.OriginSiteId.ToString(), n.OriginSiteCode);
        Chg("destinationRef", s.DestinationRef, n.DestinationRef);
        Chg("warehouseReadyAt", T(s.WarehouseReadyAt), T(n.ReadyUtc));
        Chg("window.start", T(s.WindowStart), T(n.StartUtc));
        Chg("window.end", T(s.WindowEnd), T(n.EndUtc));
        Chg("window.timeZone", s.WindowTimeZone, n.TimeZone);

        foreach (var l in n.Lines)
        {
            var existing = s.Lines.FirstOrDefault(x => x.ExternalLineId == l.ExternalLineId);
            if (existing is null)
            {
                changes.Add(new Change($"line[{l.ExternalLineId}]", null, $"{IntakeValidator.Qty(l.Quantity)} {l.Unit}"));
                s.Lines.Add(new ShipmentLine
                {
                    ShipmentId = s.Id, OrganizationId = s.OrganizationId, ExternalLineId = l.ExternalLineId,
                    Quantity = l.Quantity, OriginalQuantity = l.Quantity, Unit = l.Unit
                });
                continue;
            }
            Chg($"line[{l.ExternalLineId}].quantity", IntakeValidator.Qty(existing.Quantity), IntakeValidator.Qty(l.Quantity));
            Chg($"line[{l.ExternalLineId}].unit", existing.Unit, l.Unit);
            existing.Quantity = l.Quantity;
            existing.Unit = l.Unit;
        }
        foreach (var gone in s.Lines.Where(x => n.Lines.All(l => l.ExternalLineId != x.ExternalLineId) && x.Quantity != 0))
        {
            changes.Add(new Change($"line[{gone.ExternalLineId}].quantity", IntakeValidator.Qty(gone.Quantity), "0"));
            gone.Quantity = 0;   // the original quantity stays on the line
        }

        s.OriginSiteId = n.OriginSiteId; s.DestinationRef = n.DestinationRef;
        s.WarehouseReadyAt = n.ReadyUtc; s.WindowStart = n.StartUtc; s.WindowEnd = n.EndUtc; s.WindowTimeZone = n.TimeZone;
        s.Status = n.ReadyUtc is null ? ShipmentStatus.Draft : ShipmentStatus.ReadyForPlanning;
        s.CurrentSourceRevision = n.SourceRevision; s.CurrentRevisionOrder = n.RevisionOrder;
        s.UpdatedAt = DateTimeOffset.UtcNow;
        s.Version++;

        var rev = NewRevision(s, n, importId, n.ChangeReason, changes);
        s.CurrentRevisionId = rev.Id;
        db.ShipmentRevisions.Add(rev);

        var item = NewItem(importId, n.ExternalShipmentId, n.SourceRevision, rows, IntakeOutcome.Revised,
            new List<Reason>(), s.Id, rev.Id, null, n.OriginSiteId, n.Fingerprint);
        db.ShipmentImportItems.Add(item);
        AuditWriter.Add(db, _actor, _http, "shipment.revise", "Shipment", s.Id, s.Version, s.OrganizationId, s.OriginSiteId, n.ChangeReason);
        return item;
    }

    private ShipmentRevision NewRevision(Shipment s, Normalized n, Guid importId, string? reason, List<Change> changes) => new()
    {
        ShipmentId = s.Id, OrganizationId = s.OrganizationId, ConnectionId = s.ConnectionId,
        ExternalShipmentId = n.ExternalShipmentId, SourceRevision = n.SourceRevision, RevisionOrder = n.RevisionOrder,
        PayloadFingerprint = n.Fingerprint, SourceMessageId = n.SourceMessageId, ImportId = importId,
        OriginSiteId = n.OriginSiteId, DestinationRef = n.DestinationRef, WarehouseReadyAt = n.ReadyUtc,
        WindowStart = n.StartUtc, WindowEnd = n.EndUtc, WindowTimeZone = n.TimeZone,
        LinesJson = IntakeJson.Write(n.Lines.Select(l => new LineSnapshot(l.ExternalLineId, IntakeValidator.Qty(l.Quantity), l.Unit))),
        ChangeReason = reason, ChangeSummaryJson = IntakeJson.Write(changes),
        AppliedByUserId = _actor.UserId, AppliedAt = DateTimeOffset.UtcNow
    };

    private ShipmentImportItem Record(Normalized n, Guid importId, string rows, string outcome, Reason? reason,
        Guid? shipmentId, Guid? revisionId, Guid? originalImportId)
    {
        var item = NewItem(importId, n.ExternalShipmentId, n.SourceRevision, rows, outcome,
            reason is null ? new List<Reason>() : new List<Reason> { reason },
            shipmentId, revisionId, originalImportId, n.OriginSiteId, n.Fingerprint);
        db.ShipmentImportItems.Add(item);
        if (outcome != IntakeOutcome.Replay) Audit(item);   // a clean replay changes nothing and needs no audit event
        return item;
    }

    private ShipmentImportItem NewItem(Guid importId, string ext, string rev, string rows, string outcome,
        List<Reason> reasons, Guid? shipmentId, Guid? revisionId, Guid? originalImportId, Guid? siteId, string? fingerprint) => new()
    {
        ImportId = importId, OrganizationId = _conn.OrganizationId, ConnectionId = _conn.Id,
        ExternalShipmentId = ext, SourceRevision = rev, Rows = rows, Outcome = outcome,
        ReasonsJson = IntakeJson.Write(reasons), ShipmentId = shipmentId, RevisionId = revisionId,
        OriginalImportId = originalImportId, OriginSiteId = siteId, PayloadFingerprint = fingerprint,
        SubmittedByUserId = _actor.UserId,
        ReviewState = IntakeOutcome.NeedsReview(outcome) ? ReviewStates.Open : ReviewStates.None
    };

    private void Audit(ShipmentImportItem item) =>
        AuditWriter.Add(db, _actor, _http, "shipment_import_item." + item.Outcome.ToLowerInvariant(), "ShipmentImportItem",
            item.Id, item.Version, item.OrganizationId, item.OriginSiteId, item.ReasonsJson.Length > 480 ? item.ReasonsJson[..480] : item.ReasonsJson);

    private static string Trunc(string? v, int max)
    {
        var t = v?.Trim() ?? "";
        return t.Length <= max ? t : t[..max];
    }
}
