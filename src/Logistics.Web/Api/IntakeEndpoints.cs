using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Logistics.Core.Data;
using Logistics.Core.Domain;
using Logistics.Web.Access;
using Logistics.Web.Intake;
using Microsoft.EntityFrameworkCore;

namespace Logistics.Web.Api;

public sealed record WindowDto(string Start, string End, string TimeZone);
public sealed record ShipmentLineDto(string ExternalLineId, string AuthorizedQuantity, string OriginalQuantity,
    string UnplannedQuantity, string Unit);
public sealed record ShipmentDto(Guid Id, string ConnectionCode, string ExternalShipmentId, Guid OriginSiteId,
    string OriginSiteCode, string DestinationRef, string Status, string CurrentSourceRevision, string? WarehouseReadyAt,
    WindowDto CurrentWindow, WindowDto OriginalWindow, List<ShipmentLineDto> Lines, long Version, DateTimeOffset UpdatedAt);
public sealed record RevisionDto(Guid Id, string SourceRevision, string PayloadFingerprint, string? SourceMessageId,
    Guid ImportId, DateTimeOffset AppliedAt, string? ChangeReason, List<Change> Changes, List<LineSnapshot> Lines,
    WindowDto Window, string DestinationRef, string? WarehouseReadyAt);
public sealed record ItemDto(Guid Id, Guid ImportId, string ExternalShipmentId, string SourceRevision, string Rows,
    string Outcome, List<Reason> Reasons, Guid? ShipmentId, Guid? OriginalImportId, string ReviewState,
    string? ReviewNote, string? ReviewedBy, DateTimeOffset? ReviewedAt, long Version);
public sealed record ImportCounts(int Created, int Revised, int Replay, int Conflict, int Held, int MappingRequired, int Invalid);
public sealed record ImportDto(Guid Id, string Channel, string ConnectionCode, string? FileName, string? FileSha256,
    string Status, string SubmittedBy, DateTimeOffset SubmittedAt, int? RowCount, ImportCounts Counts,
    string? RejectReason, string? RejectDetail, List<ItemDto> Items);
public sealed record ReviewBody(long? ExpectedVersion, string? Note);

public static class IntakeEndpoints
{
    public static void MapIntake(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization();

        api.MapPost("/shipments", PostShipment);
        api.MapGet("/shipments", ListShipments);
        api.MapGet("/shipments/export", ExportShipments);
        api.MapGet("/shipments/{id:guid}", GetShipment);
        api.MapGet("/shipments/{id:guid}/revisions", GetRevisions);

        api.MapPost("/shipment-imports", PostImport);
        api.MapGet("/shipment-imports", ListImports);
        api.MapGet("/shipment-imports/{id:guid}", GetImport);

        api.MapGet("/shipment-import-items", ListItems);
        api.MapPost("/shipment-import-items/{id:guid}/review", ReviewItem);
    }

    // ------------------------------------------------------------------ helpers

    private static string Local(DateTimeOffset utc, string zone)
    {
        var shown = TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var tz) ? TimeZoneInfo.ConvertTime(utc, tz) : utc;
        return shown.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
    }

    private static WindowDto Window(DateTimeOffset s, DateTimeOffset e, string zone) => new(Local(s, zone), Local(e, zone), zone);

    private static ItemDto ToDto(ShipmentImportItem i) => new(i.Id, i.ImportId, i.ExternalShipmentId, i.SourceRevision, i.Rows,
        i.Outcome, IntakeJson.ReadList<Reason>(i.ReasonsJson), i.ShipmentId, i.OriginalImportId, i.ReviewState, i.ReviewNote,
        i.ReviewedByUserName, i.ReviewedAt, i.Version);

    private static ImportCounts CountsOf(IEnumerable<ShipmentImportItem> items)
    {
        var l = items.ToList();
        int N(string o) => l.Count(i => i.Outcome == o);
        return new ImportCounts(N(IntakeOutcome.Created), N(IntakeOutcome.Revised), N(IntakeOutcome.Replay),
            N(IntakeOutcome.Conflict), N(IntakeOutcome.Held), N(IntakeOutcome.MappingRequired), N(IntakeOutcome.Invalid));
    }

    private static async Task<List<ShipmentDto>> ToDtos(LogisticsDbContext db, List<Shipment> shipments, CancellationToken ct)
    {
        var siteIds = shipments.Select(s => s.OriginSiteId).Distinct().ToList();
        var connIds = shipments.Select(s => s.ConnectionId).Distinct().ToList();
        var sites = await db.Sites.AsNoTracking().Where(s => siteIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Code, ct);
        var conns = await db.SourceConnections.AsNoTracking().Where(c => connIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Code, ct);
        return shipments.Select(s => new ShipmentDto(s.Id, conns[s.ConnectionId], s.ExternalShipmentId, s.OriginSiteId,
            sites[s.OriginSiteId], s.DestinationRef, s.Status, s.CurrentSourceRevision,
            s.WarehouseReadyAt is null ? null : Local(s.WarehouseReadyAt.Value, s.WindowTimeZone),
            Window(s.WindowStart, s.WindowEnd, s.WindowTimeZone),
            Window(s.OriginalWindowStart, s.OriginalWindowEnd, s.WindowTimeZone),
            s.Lines.OrderBy(l => l.ExternalLineId, StringComparer.Ordinal).Select(l => new ShipmentLineDto(l.ExternalLineId,
                IntakeValidator.Qty(l.Quantity), IntakeValidator.Qty(l.OriginalQuantity),
                IntakeValidator.Qty(l.Quantity), l.Unit)).ToList(),
            s.Version, s.UpdatedAt)).ToList();
    }

    /// <summary>Shipments the caller may see: the site must be covered by a read-capable grant.</summary>
    private static IQueryable<Shipment> VisibleShipments(LogisticsDbContext db, List<Guid> siteIds) =>
        db.Shipments.AsNoTracking().Include(s => s.Lines).Where(s => siteIds.Contains(s.OriginSiteId));

    /// <summary>Receipt items the caller may see: site in scope, or submitted by the caller, or the caller administers the organization.</summary>
    private static IQueryable<ShipmentImportItem> VisibleItems(LogisticsDbContext db, AccessContext a)
    {
        var orgIds = a.Grants.Where(g => Policy.ReadRoles.Contains(g.Role)).Select(g => g.OrganizationId).Distinct().ToList();
        var siteIds = a.SiteIdsFor(Policy.ReadRoles);
        var adminOrgIds = a.Grants.Where(g => g.Role == Roles.OrganizationAdministrator).Select(g => g.OrganizationId).Distinct().ToList();
        var me = a.UserId;
        return db.ShipmentImportItems.AsNoTracking().Where(i => orgIds.Contains(i.OrganizationId) &&
            ((i.OriginSiteId != null && siteIds.Contains(i.OriginSiteId.Value)) || i.SubmittedByUserId == me ||
             adminOrgIds.Contains(i.OrganizationId)));
    }

    private static (Guid? OrgId, IResult? Failure) ResolveOrg(AccessContext a, string? code)
    {
        var orgs = a.Grants.Where(g => Policy.WriteRoles.Contains(g.Role)).Select(g => (g.OrganizationId, g.OrganizationCode))
            .Distinct().ToList();
        if (orgs.Count == 0) return (null, Problems.Forbidden());
        if (!string.IsNullOrWhiteSpace(code))
        {
            var hit = orgs.FirstOrDefault(o => string.Equals(o.OrganizationCode, code.Trim(), StringComparison.OrdinalIgnoreCase));
            return hit.OrganizationId == Guid.Empty ? (null, Problems.NotFound()) : (hit.OrganizationId, null);
        }
        if (orgs.Count == 1) return (orgs[0].OrganizationId, null);
        var e = new Errors();
        e.Add("organization", "Required: you can submit for more than one organization.");
        return (null, e.Result());
    }

    private static async Task<(SourceConnection? Conn, IResult? Failure)> ResolveConnection(
        LogisticsDbContext db, Guid orgId, string? code, string kind, CancellationToken ct)
    {
        var c = (code ?? (kind == ConnectionKinds.Manual ? "MANUAL" : "")).Trim();
        var conn = string.IsNullOrEmpty(c) ? null : await db.SourceConnections.AsNoTracking()
            .FirstOrDefaultAsync(x => x.OrganizationId == orgId && x.Code == c && x.IsActive && x.Kind == kind, ct);
        if (conn is not null) return (conn, null);
        var e = new Errors();
        e.Add("connection", $"Unknown or inactive {kind} connection.");
        return (null, e.Result());
    }

    private static async Task<ShipmentImport> NewImport(LogisticsDbContext db, AccessContext a, HttpContext http,
        SourceConnection conn, string channel, string? fileName, string? sha, int rows, CancellationToken ct)
    {
        var imp = new ShipmentImport
        {
            OrganizationId = conn.OrganizationId, ConnectionId = conn.Id, Channel = channel,
            FileName = fileName is { Length: > 260 } ? fileName[..260] : fileName, FileSha256 = sha,
            SubmittedByUserId = a.UserId, SubmittedByUserName = a.UserName, RowCount = rows,
            CorrelationId = http.TraceIdentifier
        };
        db.ShipmentImports.Add(imp);
        AuditWriter.Add(db, a, http, "shipment_import.submit", "ShipmentImport", imp.Id, 1, conn.OrganizationId, null, channel);
        await db.SaveChangesAsync(ct);
        return imp;
    }

    private static async Task Finish(LogisticsDbContext db, Guid importId, List<ShipmentImportItem> items, CancellationToken ct)
    {
        var imp = await db.ShipmentImports.FirstAsync(i => i.Id == importId, ct);
        var c = CountsOf(items);
        imp.CreatedCount = c.Created; imp.RevisedCount = c.Revised; imp.ReplayCount = c.Replay; imp.ConflictCount = c.Conflict;
        imp.HeldCount = c.Held; imp.MappingRequiredCount = c.MappingRequired; imp.InvalidCount = c.Invalid;
        await db.SaveChangesAsync(ct);
    }

    private static async Task<IResult> Rejected(LogisticsDbContext db, AccessContext a, HttpContext http, SourceConnection conn,
        string? fileName, string? sha, int rows, string code, string detail, int status, CancellationToken ct)
    {
        var imp = await NewImport(db, a, http, conn, ConnectionKinds.Csv, fileName, sha, rows, ct);
        imp.Status = "Rejected"; imp.RejectReason = code; imp.RejectDetail = detail.Length > 500 ? detail[..500] : detail;
        await db.SaveChangesAsync(ct);
        return Results.Json(ToImportDto(imp, conn.Code, new List<ShipmentImportItem>(), true), statusCode: status);
    }

    private static ImportDto ToImportDto(ShipmentImport i, string connectionCode, List<ShipmentImportItem> items, bool submitter) =>
        new(i.Id, i.Channel, connectionCode, i.FileName, i.FileSha256, i.Status, i.SubmittedByUserName, i.SubmittedAt,
            submitter ? i.RowCount : null, CountsOf(items), i.RejectReason, i.RejectDetail, items.Select(x => ToDto(x)).ToList());

    private static IResult ItemResult(ShipmentImportItem item) => Results.Json(ToDto(item), statusCode: item.Outcome switch
    {
        IntakeOutcome.Created => 201,
        IntakeOutcome.Revised or IntakeOutcome.Replay => 200,
        IntakeOutcome.Invalid or IntakeOutcome.MappingRequired => 400,
        _ => 409
    });

    // ------------------------------------------------------------------ writes

    /// <summary>Manual entry. Same validator, same processor, same receipt as a CSV row (TL-G03).</summary>
    private static async Task<IResult> PostShipment(ClaimsPrincipal user, AccessResolver resolver, LogisticsDbContext db,
        HttpContext http, IConfiguration config, IntakeRequest body, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        var (orgId, orgFail) = ResolveOrg(access, body.Organization);
        if (orgId is null) return orgFail!;
        var (conn, connFail) = await ResolveConnection(db, orgId.Value, body.Connection, ConnectionKinds.Manual, ct);
        if (conn is null) return connFail!;

        var imp = await NewImport(db, access, http, conn, "Manual", null, null, 1, ct);
        var processor = new IntakeProcessor(db, IntakeLimits.From(config));
        await processor.InitAsync(conn, access, http, ct);
        var item = await processor.ProcessAsync(imp.Id, body, "1", null, ct);
        await Finish(db, imp.Id, new List<ShipmentImportItem> { item }, ct);
        return ItemResult(item);
    }

    /// <summary>
    /// CSV import. The body is the raw CSV text. Query: organization (if you have several), connection, fileName.
    /// Whole-file problems (too big, too many rows, bad columns, broken quoting) store only a Rejected receipt.
    /// Otherwise each shipment is decided on its own and every decision is listed in the receipt.
    /// </summary>
    private static async Task<IResult> PostImport(ClaimsPrincipal user, AccessResolver resolver, LogisticsDbContext db,
        HttpContext http, IConfiguration config, string? organization, string? connection, string? fileName, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        var (orgId, orgFail) = ResolveOrg(access, organization);
        if (orgId is null) return orgFail!;
        var (conn, connFail) = await ResolveConnection(db, orgId.Value, connection, ConnectionKinds.Csv, ct);
        if (conn is null) return connFail!;

        var limits = IntakeLimits.From(config);
        var name = fileName?.Trim();

        if (http.Request.ContentLength > limits.MaxFileBytes)
            return await Rejected(db, access, http, conn, name, null, 0, "FILE_TOO_LARGE",
                $"The file is larger than {limits.MaxFileBytes} bytes.", 413, ct);

        // Read at most MaxFileBytes + 1 so a body without a declared length cannot exhaust memory.
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > limits.MaxFileBytes)
                return await Rejected(db, access, http, conn, name, null, 0, "FILE_TOO_LARGE",
                    $"The file is larger than {limits.MaxFileBytes} bytes.", 413, ct);
        }
        var bytes = buffer.ToArray();
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            return await Rejected(db, access, http, conn, name, sha, 0, "MALFORMED_CSV", "The file is not valid UTF-8 text.", 400, ct);
        }

        var (groups, dataRows, failure) = CsvIntake.Parse(text, limits.MaxRows);
        if (groups is null)
            return await Rejected(db, access, http, conn, name, sha, dataRows, failure!.Code, failure.Detail, 400, ct);

        var imp = await NewImport(db, access, http, conn, "Csv", name, sha, dataRows, ct);
        var processor = new IntakeProcessor(db, limits);
        await processor.InitAsync(conn, access, http, ct);

        var items = new List<ShipmentImportItem>();
        foreach (var g in groups)
        {
            items.Add(g.PreReasons.Count > 0
                ? await processor.RecordRejectedAsync(imp.Id, g.Request, g.Rows, g.PreReasons, ct)
                : await processor.ProcessAsync(imp.Id, g.Request, g.Rows, g.FirstRow, ct));
        }
        await Finish(db, imp.Id, items, ct);

        var saved = await db.ShipmentImports.AsNoTracking().FirstAsync(i => i.Id == imp.Id, ct);
        return Results.Json(ToImportDto(saved, conn.Code, items, true), statusCode: 200);
    }

    private static async Task<IResult> ReviewItem(Guid id, ClaimsPrincipal user, AccessResolver resolver, LogisticsDbContext db,
        HttpContext http, ReviewBody body, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        if (!await VisibleItems(db, access).AnyAsync(i => i.Id == id, ct)) return Problems.NotFound();

        var item = await db.ShipmentImportItems.FirstAsync(i => i.Id == id, ct);
        if (item.OriginSiteId is not null)
        {
            var gate = access.Gate(item.OrganizationId, item.OriginSiteId.Value, Policy.WriteRoles);
            if (gate is not null) return gate;
        }
        else if (!access.HasRole(item.OrganizationId, Policy.AdminOnly) &&
                 !(item.SubmittedByUserId == access.UserId && access.HasRole(item.OrganizationId, Policy.WriteRoles)))
            return Problems.Forbidden();

        var errors = new Errors();
        if (body.ExpectedVersion is null) errors.Add("expectedVersion", "Required.");
        var note = body.Note?.Trim();
        if (string.IsNullOrEmpty(note) || note.Length > 500) errors.Add("note", "Required, up to 500 characters.");
        if (errors.Any) return errors.Result();

        if (item.ReviewState != ReviewStates.Open) return Problems.Conflict("This item is not waiting for review.");
        if (item.Version != body.ExpectedVersion) return Problems.Conflict("The item was changed by someone else. Reload it and try again.");

        item.ReviewState = ReviewStates.Reviewed; item.ReviewNote = note;
        item.ReviewedByUserId = access.UserId; item.ReviewedByUserName = access.UserName; item.ReviewedAt = DateTimeOffset.UtcNow;
        item.Version++;
        AuditWriter.Add(db, access, http, "shipment_import_item.review", "ShipmentImportItem", item.Id, item.Version,
            item.OrganizationId, item.OriginSiteId, note);
        var saved = await Saving.TrySaveAsync(db, ct);
        return saved ?? Results.Ok(ToDto(item));
    }

    // ------------------------------------------------------------------ reads

    private static async Task<IResult> ListShipments(ClaimsPrincipal user, AccessResolver resolver, LogisticsDbContext db,
        int? page, int? pageSize, string? status, Guid? siteId, string? externalShipmentId, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        var siteIds = access.SiteIdsFor(Policy.ReadRoles);
        if (siteIds.Count == 0) return Problems.Forbidden();

        var (p, size) = Paging.Normalize(page, pageSize);
        var q = VisibleShipments(db, siteIds);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status);
        if (siteId is not null) q = q.Where(s => s.OriginSiteId == siteId);
        if (!string.IsNullOrWhiteSpace(externalShipmentId)) q = q.Where(s => s.ExternalShipmentId == externalShipmentId);

        var total = await q.CountAsync(ct);
        var rows = await q.OrderBy(s => s.CreatedAt).ThenBy(s => s.Id).Skip((p - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(new { total, page = p, pageSize = size, items = await ToDtos(db, rows, ct) });
    }

    private static async Task<IResult> GetShipment(Guid id, ClaimsPrincipal user, AccessResolver resolver, LogisticsDbContext db, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        var siteIds = access.SiteIdsFor(Policy.ReadRoles);
        if (siteIds.Count == 0) return Problems.Forbidden();
        var s = await VisibleShipments(db, siteIds).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return Problems.NotFound();
        return Results.Ok((await ToDtos(db, new List<Shipment> { s }, ct))[0]);
    }

    private static async Task<IResult> GetRevisions(Guid id, ClaimsPrincipal user, AccessResolver resolver, LogisticsDbContext db, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        var siteIds = access.SiteIdsFor(Policy.ReadRoles);
        if (siteIds.Count == 0) return Problems.Forbidden();
        var visible = await db.Shipments.AsNoTracking().AnyAsync(x => x.Id == id && siteIds.Contains(x.OriginSiteId), ct);
        if (!visible) return Problems.NotFound();
        var revs = await db.ShipmentRevisions.AsNoTracking().Where(r => r.ShipmentId == id).OrderBy(r => r.RevisionOrder).ToListAsync(ct);
        return Results.Ok(revs.Select(r => new RevisionDto(r.Id, r.SourceRevision, r.PayloadFingerprint, r.SourceMessageId, r.ImportId,
            r.AppliedAt, r.ChangeReason, IntakeJson.ReadList<Change>(r.ChangeSummaryJson), IntakeJson.ReadList<LineSnapshot>(r.LinesJson),
            Window(r.WindowStart, r.WindowEnd, r.WindowTimeZone), r.DestinationRef,
            r.WarehouseReadyAt is null ? null : Local(r.WarehouseReadyAt.Value, r.WindowTimeZone))).ToList());
    }

    private static async Task<IResult> ExportShipments(ClaimsPrincipal user, AccessResolver resolver, LogisticsDbContext db, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        var siteIds = access.SiteIdsFor(Policy.ReadRoles);
        if (siteIds.Count == 0) return Problems.Forbidden();

        var rows = await VisibleShipments(db, siteIds).OrderBy(s => s.CreatedAt).ThenBy(s => s.Id).Take(5000).ToListAsync(ct);
        var dtos = await ToDtos(db, rows, ct);
        var sb = new StringBuilder("connection,external_shipment_id,source_revision,status,origin_site,destination,window_start,window_end,time_zone,external_line_id,quantity,unit\r\n");
        foreach (var d in dtos)
            foreach (var l in d.Lines)
                sb.Append(string.Join(",", new[]
                {
                    d.ConnectionCode, d.ExternalShipmentId, d.CurrentSourceRevision, d.Status, d.OriginSiteCode, d.DestinationRef,
                    d.CurrentWindow.Start, d.CurrentWindow.End, d.CurrentWindow.TimeZone, l.ExternalLineId, l.AuthorizedQuantity, l.Unit
                }.Select(Csv.Cell))).Append("\r\n");
        return Results.Text(sb.ToString(), "text/csv");
    }

    private static async Task<IResult> ListImports(ClaimsPrincipal user, AccessResolver resolver, LogisticsDbContext db,
        int? page, int? pageSize, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        var visible = VisibleItems(db, access);
        if (!access.Grants.Any(g => Policy.ReadRoles.Contains(g.Role))) return Problems.Forbidden();

        var (p, size) = Paging.Normalize(page, pageSize);
        var q = db.ShipmentImports.AsNoTracking().Where(i => i.SubmittedByUserId == access.UserId || visible.Any(x => x.ImportId == i.Id));
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(i => i.SubmittedAt).ThenBy(i => i.Id).Skip((p - 1) * size).Take(size).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var counts = await visible.Where(x => ids.Contains(x.ImportId)).GroupBy(x => x.ImportId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var items = rows.Select(r => new
        {
            r.Id, r.Channel, r.FileName, r.Status, SubmittedBy = r.SubmittedByUserName, r.SubmittedAt, r.RejectReason,
            ItemCount = counts.GetValueOrDefault(r.Id)
        });
        return Results.Ok(new { total, page = p, pageSize = size, items });
    }

    private static async Task<IResult> GetImport(Guid id, ClaimsPrincipal user, AccessResolver resolver, LogisticsDbContext db, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        if (!access.Grants.Any(g => Policy.ReadRoles.Contains(g.Role))) return Problems.Forbidden();

        var items = await VisibleItems(db, access).Where(i => i.ImportId == id).OrderBy(i => i.CreatedAt).ThenBy(i => i.Id).ToListAsync(ct);
        var imp = await db.ShipmentImports.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        var submitter = imp is not null && imp.SubmittedByUserId == access.UserId;
        // Same 404 for "does not exist" and "you may not see it".
        if (imp is null || (items.Count == 0 && !submitter)) return Problems.NotFound();
        var conn = await db.SourceConnections.AsNoTracking().FirstAsync(c => c.Id == imp.ConnectionId, ct);
        return Results.Ok(ToImportDto(imp, conn.Code, items, submitter));
    }

    private static async Task<IResult> ListItems(ClaimsPrincipal user, AccessResolver resolver, LogisticsDbContext db,
        int? page, int? pageSize, string? outcome, string? reviewState, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        if (!access.Grants.Any(g => Policy.ReadRoles.Contains(g.Role))) return Problems.Forbidden();

        var (p, size) = Paging.Normalize(page, pageSize);
        var q = VisibleItems(db, access);
        if (!string.IsNullOrWhiteSpace(outcome)) q = q.Where(i => i.Outcome == outcome);
        if (!string.IsNullOrWhiteSpace(reviewState)) q = q.Where(i => i.ReviewState == reviewState);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderBy(i => i.CreatedAt).ThenBy(i => i.Id).Skip((p - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(new { total, page = p, pageSize = size, items = rows.Select(x => ToDto(x)).ToList() });
    }
}
