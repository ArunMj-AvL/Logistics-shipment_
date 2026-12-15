using System.Net;
using System.Text;
using System.Text.Json;
using Logistics.Core.Domain;
using Logistics.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Logistics.Tests;

/// <summary>P02: manual and CSV shipment intake, receipts, revisions, isolation, and database guarantees.</summary>
[Collection("api")]
public class IntakeTests(ApiFactory factory)
{
    private const string Header =
        "source_message_id,external_shipment_id,source_revision,origin_site,destination,warehouse_ready_at,window_start,window_end,time_zone,external_line_id,quantity,unit,change_reason";

    private static string Ext() => "SO-" + Guid.NewGuid().ToString("N")[..8];

    private static object Manual(string ext, string rev = "1", string site = "NORTH-DC", string qty = "10", string unit = "CASE",
        string? ready = "2026-11-21T09:00:00+05:30", string start = "2026-11-21T11:00:00+05:30",
        string end = "2026-11-21T15:00:00+05:30", string zone = "Asia/Kolkata", string dest = "STORE-12",
        string? msg = null, string? reason = null, object[]? lines = null) => new
    {
        sourceMessageId = msg ?? "MSG-" + Guid.NewGuid().ToString("N")[..6],
        externalShipmentId = ext,
        sourceRevision = rev,
        originSiteRef = site,
        destinationRef = dest,
        warehouseReadyAt = ready,
        deliveryWindow = new { start, end, timeZone = zone },
        lines = lines ?? new object[] { new { externalLineId = "10", quantity = qty, unit } },
        changeReason = reason
    };

    private static string Row(string ext, string rev = "1", string site = "NORTH-DC", string qty = "10", string unit = "CASE",
        string line = "10", string dest = "STORE-12", string ready = "2026-11-21T09:00:00+05:30",
        string start = "2026-11-21T11:00:00+05:30", string end = "2026-11-21T15:00:00+05:30", string zone = "Asia/Kolkata",
        string msg = "MSG-1", string reason = "") =>
        $"{msg},{ext},{rev},{site},{dest},{ready},{start},{end},{zone},{line},{qty},{unit},{reason}";

    private static string Csv(params string[] rows) => Header + "\r\n" + string.Join("\r\n", rows) + "\r\n";

    private static Task<HttpResponseMessage> PostCsv(HttpClient c, string csv, string connection = "WH1") =>
        c.PostAsync($"/api/v1/shipment-imports?connection={connection}&fileName=test.csv", new StringContent(csv, Encoding.UTF8, "text/csv"));

    private static async Task<JsonElement> ItemOf(HttpResponseMessage r, string outcome, HttpStatusCode status)
    {
        var json = await r.Json();
        Assert.Equal(status, r.StatusCode);
        Assert.Equal(outcome, json.GetProperty("outcome").GetString());
        return json;
    }

    private static string FirstReason(JsonElement item) =>
        item.GetProperty("reasons").EnumerateArray().First().GetProperty("code").GetString()!;

    private static JsonElement[] Items(JsonElement import) => import.GetProperty("items").EnumerateArray().ToArray();

    private static async Task<List<JsonElement>> ShipmentsByExt(HttpClient c, string ext) =>
        await c.Items($"/api/v1/shipments?externalShipmentId={ext}");

    private static string Qty(JsonElement shipment, int line = 0) =>
        shipment.GetProperty("lines")[line].GetProperty("authorizedQuantity").GetString()!;

    private Task<int> ShipmentCount(string ext) => factory.QueryDb(db => db.Shipments.CountAsync(s => s.ExternalShipmentId == ext));
    private Task<int> RevisionCount(string ext) => factory.QueryDb(db => db.ShipmentRevisions.CountAsync(s => s.ExternalShipmentId == ext));

    // ---------------------------------------------------------------- A1: the fixture sequence

    [Fact]
    public async Task A1_intake_then_identical_replay_then_changed_quantity_under_the_same_revision()
    {
        var planner = await factory.ClientFor("planner.north");
        var ext = Ext();

        var first = await ItemOf(await planner.PostJson("/api/v1/shipments", Manual(ext)), "Created", HttpStatusCode.Created);
        var importId = first.GetProperty("importId").GetString();

        var shipment = Assert.Single(await ShipmentsByExt(planner, ext));
        Assert.Equal("10", Qty(shipment));
        Assert.Equal("10", shipment.GetProperty("lines")[0].GetProperty("unplannedQuantity").GetString());
        Assert.Equal("ReadyForPlanning", shipment.GetProperty("status").GetString());
        Assert.Equal("2026-11-21T11:00:00+05:30", shipment.GetProperty("currentWindow").GetProperty("start").GetString());

        // identical facts, new message id: returns the ORIGINAL receipt, creates nothing
        var replay = await ItemOf(await planner.PostJson("/api/v1/shipments", Manual(ext, msg: "MSG-OTHER")), "Replay", HttpStatusCode.OK);
        Assert.Equal(importId, replay.GetProperty("originalImportId").GetString());
        Assert.NotEqual(importId, replay.GetProperty("importId").GetString());

        // same revision, different quantity: held as a conflict, nothing changes
        var conflict = await ItemOf(await planner.PostJson("/api/v1/shipments", Manual(ext, qty: "99")), "Conflict", HttpStatusCode.Conflict);
        Assert.Equal("DIVERGENT_REPLAY", FirstReason(conflict));
        Assert.Equal("Open", conflict.GetProperty("reviewState").GetString());

        Assert.Equal(1, await ShipmentCount(ext));
        Assert.Equal(1, await RevisionCount(ext));
        Assert.Equal("10", Qty(Assert.Single(await ShipmentsByExt(planner, ext))));
    }

    // ---------------------------------------------------------------- manual and CSV are the same path

    [Fact]
    public async Task Manual_and_csv_requests_give_the_same_normalized_commitment()
    {
        var admin = await factory.ClientFor("admin.a");
        var ext = Ext();

        await ItemOf(await admin.PostJson("/api/v1/shipments", Manual(ext)), "Created", HttpStatusCode.Created);
        var import = await (await PostCsv(admin, Csv(Row(ext)))).Json();
        Assert.Equal("Created", Items(import)[0].GetProperty("outcome").GetString());

        var both = await ShipmentsByExt(admin, ext);
        Assert.Equal(2, both.Count);
        string Shape(JsonElement s) => string.Join("|", s.GetProperty("originSiteCode").GetString(), s.GetProperty("destinationRef").GetString(),
            s.GetProperty("status").GetString(), s.GetProperty("warehouseReadyAt").GetString(),
            s.GetProperty("currentWindow").GetRawText(), s.GetProperty("originalWindow").GetRawText(), s.GetProperty("lines").GetRawText());
        var manual = both.Single(s => s.GetProperty("connectionCode").GetString() == "MANUAL");
        var csv = both.Single(s => s.GetProperty("connectionCode").GetString() == "WH1");
        Assert.Equal(Shape(manual), Shape(csv));
    }

    [Theory]
    [InlineData("-5", "CASE", "INVALID_VALUE", "Invalid")]
    [InlineData("1.2345", "CASE", "INVALID_VALUE", "Invalid")]
    [InlineData("10", "PALLET", "UNIT_MAPPING_REQUIRED", "MappingRequired")]
    public async Task Manual_and_csv_reject_the_same_bad_values_with_the_same_code(string qty, string unit, string code, string outcome)
    {
        var admin = await factory.ClientFor("admin.a");
        var ext = Ext();

        var manual = await ItemOf(await admin.PostJson("/api/v1/shipments", Manual(ext, qty: qty, unit: unit)), outcome, HttpStatusCode.BadRequest);
        Assert.Equal(code, FirstReason(manual));

        var import = await (await PostCsv(admin, Csv(Row(ext, qty: qty, unit: unit)))).Json();
        var item = Items(import)[0];
        Assert.Equal(outcome, item.GetProperty("outcome").GetString());
        Assert.Equal(code, FirstReason(item));
        Assert.Equal(2, item.GetProperty("reasons")[0].GetProperty("row").GetInt32());   // the CSV row is kept
        Assert.Equal(0, await ShipmentCount(ext));
    }

    [Fact]
    public async Task Time_rules_are_the_same_for_both_paths()
    {
        var admin = await factory.ClientFor("admin.a");

        var local = await ItemOf(await admin.PostJson("/api/v1/shipments", Manual(Ext(), ready: "2026-11-21T09:00:00")),
            "MappingRequired", HttpStatusCode.BadRequest);
        Assert.Equal("AMBIGUOUS_LOCAL_TIME", FirstReason(local));

        var zone = await ItemOf(await admin.PostJson("/api/v1/shipments", Manual(Ext(), zone: "Mars/Olympus")),
            "MappingRequired", HttpStatusCode.BadRequest);
        Assert.Equal("UNKNOWN_TIME_ZONE", FirstReason(zone));

        var offset = await ItemOf(await admin.PostJson("/api/v1/shipments",
            Manual(Ext(), start: "2026-11-21T11:00:00+00:00", end: "2026-11-21T15:00:00+00:00")), "Invalid", HttpStatusCode.BadRequest);
        Assert.Equal("OFFSET_ZONE_MISMATCH", FirstReason(offset));

        var backwards = await ItemOf(await admin.PostJson("/api/v1/shipments",
            Manual(Ext(), start: "2026-11-21T15:00:00+05:30", end: "2026-11-21T11:00:00+05:30")), "Invalid", HttpStatusCode.BadRequest);
        Assert.Equal("INVALID_WINDOW", FirstReason(backwards));
    }

    // ---------------------------------------------------------------- CSV behaviour

    [Fact]
    public async Task A_file_reports_every_shipment_and_unmapped_rows_name_their_reason_and_row()
    {
        var admin = await factory.ClientFor("admin.a");
        var good = Ext(); var badUnit = Ext(); var badSite = Ext(); var badZone = Ext();
        var csv = Csv(Row(good), Row(badUnit, unit: "PALLET"), Row(badSite, site: "MARS-DC"), Row(badZone, zone: "Mars/Olympus"));

        var response = await PostCsv(admin, csv);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var import = await response.Json();
        var counts = import.GetProperty("counts");
        Assert.Equal(1, counts.GetProperty("created").GetInt32());
        Assert.Equal(3, counts.GetProperty("mappingRequired").GetInt32());
        Assert.Equal(4, import.GetProperty("rowCount").GetInt32());
        Assert.Equal(64, import.GetProperty("fileSha256").GetString()!.Length);

        string CodeFor(string ext) => FirstReason(Items(import).Single(i => i.GetProperty("externalShipmentId").GetString() == ext));
        Assert.Equal("UNIT_MAPPING_REQUIRED", CodeFor(badUnit));
        Assert.Equal("ORIGIN_SITE_UNRESOLVED", CodeFor(badSite));
        Assert.Equal("UNKNOWN_TIME_ZONE", CodeFor(badZone));
        Assert.Equal("3", Items(import).Single(i => i.GetProperty("externalShipmentId").GetString() == badUnit).GetProperty("rows").GetString());

        Assert.Equal(1, await ShipmentCount(good));
        Assert.Equal(0, await ShipmentCount(badUnit) + await ShipmentCount(badSite) + await ShipmentCount(badZone));
    }

    [Fact]
    public async Task Rows_of_one_shipment_are_grouped_and_inconsistent_header_fields_are_reported_with_the_row()
    {
        var admin = await factory.ClientFor("admin.a");
        var ok = Ext(); var bad = Ext();
        var csv = Csv(
            Row(ok, line: "10", qty: "4"), Row(ok, line: "20", qty: "6"),
            Row(bad, line: "10", dest: "STORE-12"), Row(bad, line: "20", dest: "STORE-99"));

        var import = await (await PostCsv(admin, csv)).Json();
        var okItem = Items(import).Single(i => i.GetProperty("externalShipmentId").GetString() == ok);
        Assert.Equal("Created", okItem.GetProperty("outcome").GetString());
        Assert.Equal("2-3", okItem.GetProperty("rows").GetString());

        var badItem = Items(import).Single(i => i.GetProperty("externalShipmentId").GetString() == bad);
        Assert.Equal("Invalid", badItem.GetProperty("outcome").GetString());
        var reason = badItem.GetProperty("reasons")[0];
        Assert.Equal("INCONSISTENT_HEADER_FIELDS", reason.GetProperty("code").GetString());
        Assert.Equal(5, reason.GetProperty("row").GetInt32());

        var shipment = Assert.Single(await ShipmentsByExt(admin, ok));
        Assert.Equal(2, shipment.GetProperty("lines").GetArrayLength());
        Assert.Equal(0, await ShipmentCount(bad));
    }

    [Fact]
    public async Task The_same_file_sent_twice_creates_no_new_freight_and_points_to_the_first_receipt()
    {
        var admin = await factory.ClientFor("admin.a");
        var ext = Ext();
        var csv = Csv(Row(ext));

        var first = await (await PostCsv(admin, csv)).Json();
        var second = await (await PostCsv(admin, csv)).Json();
        Assert.Equal(1, second.GetProperty("counts").GetProperty("replay").GetInt32());
        Assert.Equal(0, second.GetProperty("counts").GetProperty("created").GetInt32());
        Assert.Equal(first.GetProperty("fileSha256").GetString(), second.GetProperty("fileSha256").GetString());
        Assert.Equal(first.GetProperty("id").GetString(), Items(second)[0].GetProperty("originalImportId").GetString());
        Assert.Equal(1, await ShipmentCount(ext));
        Assert.Equal(1, await RevisionCount(ext));
    }

    [Fact]
    public async Task An_independent_connection_with_the_same_reference_is_a_separate_shipment()
    {
        var admin = await factory.ClientFor("admin.a");
        var ext = Ext();
        await PostCsv(admin, Csv(Row(ext)), "WH1");
        var second = await (await PostCsv(admin, Csv(Row(ext)), "WH2")).Json();
        Assert.Equal("Created", Items(second)[0].GetProperty("outcome").GetString());

        var both = await ShipmentsByExt(admin, ext);
        Assert.Equal(new[] { "WH1", "WH2" }, both.Select(s => s.GetProperty("connectionCode").GetString()!).OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task Whole_file_problems_store_only_a_rejected_receipt()
    {
        var admin = await factory.ClientFor("admin.a");
        var before = await factory.QueryDb(db => db.Shipments.CountAsync());

        var huge = await PostCsv(admin, new string('x', 300_000));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, huge.StatusCode);
        var hugeJson = await huge.Json();
        Assert.Equal("Rejected", hugeJson.GetProperty("status").GetString());
        Assert.Equal("FILE_TOO_LARGE", hugeJson.GetProperty("rejectReason").GetString());

        var many = await PostCsv(admin, Csv(Enumerable.Repeat(Row(Ext()), 501).ToArray()));
        Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
        Assert.Equal("FILE_TOO_MANY_ROWS", (await many.Json()).GetProperty("rejectReason").GetString());

        var noColumns = await PostCsv(admin, "external_shipment_id,quantity\r\nSO-1,5\r\n");
        Assert.Equal(HttpStatusCode.BadRequest, noColumns.StatusCode);
        Assert.Equal("MISSING_COLUMNS", (await noColumns.Json()).GetProperty("rejectReason").GetString());

        var broken = await PostCsv(admin, Header + "\r\n\"unclosed,1,2\r\n");
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
        Assert.Equal("MALFORMED_CSV", (await broken.Json()).GetProperty("rejectReason").GetString());

        var empty = await PostCsv(admin, "");
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        Assert.Equal(before, await factory.QueryDb(db => db.Shipments.CountAsync()));
        Assert.True(await factory.QueryDb(db => db.ShipmentImports.CountAsync(i => i.Status == "Rejected")) >= 5);
    }

    [Fact]
    public async Task Unknown_connection_and_malformed_json_give_400()
    {
        var admin = await factory.ClientFor("admin.a");
        Assert.Equal(HttpStatusCode.BadRequest, (await PostCsv(admin, Csv(Row(Ext())), "NOPE")).StatusCode);
        var bad = await admin.PostAsync("/api/v1/shipments", new StringContent("{ not json", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    // ---------------------------------------------------------------- revisions

    [Fact]
    public async Task A_newer_revision_rewrites_the_shipment_but_keeps_the_original_promise_and_history()
    {
        var planner = await factory.ClientFor("planner.north");
        var ext = Ext();
        await ItemOf(await planner.PostJson("/api/v1/shipments", Manual(ext, lines: new object[]
        {
            new { externalLineId = "10", quantity = "10", unit = "CASE" },
            new { externalLineId = "20", quantity = "5", unit = "CASE" }
        })), "Created", HttpStatusCode.Created);

        await ItemOf(await planner.PostJson("/api/v1/shipments", Manual(ext, rev: "2", reason: "Customer moved the slot",
            start: "2026-11-21T12:00:00+05:30", end: "2026-11-21T16:00:00+05:30",
            lines: new object[] { new { externalLineId = "10", quantity = "8", unit = "CASE" } })), "Revised", HttpStatusCode.OK);

        var s = Assert.Single(await ShipmentsByExt(planner, ext));
        Assert.Equal("2", s.GetProperty("currentSourceRevision").GetString());
        Assert.Equal("2026-11-21T12:00:00+05:30", s.GetProperty("currentWindow").GetProperty("start").GetString());
        Assert.Equal("2026-11-21T11:00:00+05:30", s.GetProperty("originalWindow").GetProperty("start").GetString());
        var line10 = s.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("externalLineId").GetString() == "10");
        Assert.Equal("8", line10.GetProperty("authorizedQuantity").GetString());
        Assert.Equal("10", line10.GetProperty("originalQuantity").GetString());
        var line20 = s.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("externalLineId").GetString() == "20");
        Assert.Equal("0", line20.GetProperty("authorizedQuantity").GetString());   // dropped by the source
        Assert.Equal("5", line20.GetProperty("originalQuantity").GetString());

        var revisions = await (await planner.GetAsync($"/api/v1/shipments/{s.GetProperty("id").GetString()}/revisions")).Json();
        Assert.Equal(2, revisions.GetArrayLength());
        Assert.Equal("Customer moved the slot", revisions[1].GetProperty("changeReason").GetString());
        Assert.Contains(revisions[1].GetProperty("changes").EnumerateArray(), c => c.GetProperty("field").GetString() == "line[10].quantity");
        Assert.Equal(2, await RevisionCount(ext));
    }

    [Fact]
    public async Task A_stale_revision_is_held_for_review_and_changes_nothing()
    {
        var planner = await factory.ClientFor("planner.north");
        var ext = Ext();
        await planner.PostJson("/api/v1/shipments", Manual(ext, rev: "2", qty: "12"));

        var stale = await ItemOf(await planner.PostJson("/api/v1/shipments", Manual(ext, rev: "1", qty: "10")), "Held", HttpStatusCode.Conflict);
        Assert.Equal("STALE_REVISION", FirstReason(stale));
        Assert.Equal("12", Qty(Assert.Single(await ShipmentsByExt(planner, ext))));
        Assert.Equal(1, await RevisionCount(ext));

        // the held item can be found and a person can record the decision
        var open = await planner.Items("/api/v1/shipment-import-items?outcome=Held&reviewState=Open");
        Assert.Contains(open, i => i.GetProperty("id").GetString() == stale.GetProperty("id").GetString());

        var id = stale.GetProperty("id").GetString();
        var done = await planner.PostJson($"/api/v1/shipment-import-items/{id}/review", new { expectedVersion = 1, note = "Source is behind; ignore." });
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Equal("Reviewed", (await done.Json()).GetProperty("reviewState").GetString());
        Assert.Equal(HttpStatusCode.Conflict,
            (await planner.PostJson($"/api/v1/shipment-import-items/{id}/review", new { expectedVersion = 2, note = "again" })).StatusCode);
    }

    [Fact]
    public async Task Review_needs_a_write_role_and_a_note_and_hides_other_tenants()
    {
        var planner = await factory.ClientFor("planner.north");
        var ext = Ext();
        await planner.PostJson("/api/v1/shipments", Manual(ext, rev: "2"));
        var item = await ItemOf(await planner.PostJson("/api/v1/shipments", Manual(ext, rev: "1", qty: "3")), "Held", HttpStatusCode.Conflict);
        var id = item.GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.Forbidden, (await (await factory.ClientFor("auditor.a"))
            .PostJson($"/api/v1/shipment-import-items/{id}/review", new { expectedVersion = 1, note = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await factory.ClientFor("admin.b"))
            .PostJson($"/api/v1/shipment-import-items/{id}/review", new { expectedVersion = 1, note = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await planner.PostJson($"/api/v1/shipment-import-items/{id}/review", new { expectedVersion = 1, note = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await planner.PostJson($"/api/v1/shipment-import-items/{id}/review", new { expectedVersion = 7, note = "stale" })).StatusCode);
    }

    [Fact]
    public async Task After_physical_activity_starts_a_source_change_is_held_not_applied()
    {
        var planner = await factory.ClientFor("planner.north");
        var ext = Ext();
        var created = await (await planner.PostJson("/api/v1/shipments", Manual(ext))).Json();
        var shipmentId = Guid.Parse(created.GetProperty("shipmentId").GetString()!);
        await factory.RunDb(db => db.Shipments.Where(s => s.Id == shipmentId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PhysicalActivityStarted, true)));

        var held = await ItemOf(await planner.PostJson("/api/v1/shipments", Manual(ext, rev: "2", qty: "1")), "Held", HttpStatusCode.Conflict);
        Assert.Equal("IN_FLIGHT_AMENDMENT_REVIEW", FirstReason(held));
        Assert.Equal("10", Qty(Assert.Single(await ShipmentsByExt(planner, ext))));
    }

    // ---------------------------------------------------------------- scope and isolation

    [Fact]
    public async Task Scope_decides_who_can_submit_and_who_can_see()
    {
        var admin = await factory.ClientFor("admin.a");
        var planner = await factory.ClientFor("planner.north");
        var south = Ext();
        var north = Ext();

        // admin creates one shipment in each site
        await ItemOf(await admin.PostJson("/api/v1/shipments", Manual(south, site: "SOUTH-DC")), "Created", HttpStatusCode.Created);
        var northCreated = await ItemOf(await admin.PostJson("/api/v1/shipments", Manual(north)), "Created", HttpStatusCode.Created);
        var southId = Assert.Single(await ShipmentsByExt(admin, south)).GetProperty("id").GetString();

        // planner.north can submit for NORTH only; SOUTH looks exactly like an unknown site
        var refused = await ItemOf(await planner.PostJson("/api/v1/shipments", Manual(Ext(), site: "SOUTH-DC")), "MappingRequired", HttpStatusCode.BadRequest);
        var unknown = await ItemOf(await planner.PostJson("/api/v1/shipments", Manual(Ext(), site: "MARS-DC")), "MappingRequired", HttpStatusCode.BadRequest);
        Assert.Equal(FirstReason(unknown), FirstReason(refused));
        Assert.Equal(unknown.GetProperty("reasons")[0].GetProperty("message").GetString(), refused.GetProperty("reasons")[0].GetProperty("message").GetString());

        // planner.north cannot see or reach the SOUTH shipment, and cannot hijack it by re-submitting from NORTH
        Assert.Empty(await ShipmentsByExt(planner, south));
        Assert.Equal(HttpStatusCode.NotFound, (await planner.GetAsync($"/api/v1/shipments/{southId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.GetAsync($"/api/v1/shipments/{southId}/revisions")).StatusCode);
        var hijack = await ItemOf(await planner.PostJson("/api/v1/shipments", Manual(south)), "Held", HttpStatusCode.Conflict);
        Assert.Equal("SHIPMENT_SITE_NOT_PERMITTED", FirstReason(hijack));
        Assert.Equal(JsonValueKind.Null, hijack.GetProperty("shipmentId").ValueKind);
        Assert.Equal(JsonValueKind.Null, hijack.GetProperty("originalImportId").ValueKind);

        // the receipt of admin's NORTH submission is visible to planner.north; the SOUTH one is not
        Assert.Equal(HttpStatusCode.OK, (await planner.GetAsync($"/api/v1/shipment-imports/{northCreated.GetProperty("importId").GetString()}")).StatusCode);
        var southImport = await (await admin.PostJson("/api/v1/shipments", Manual(south, site: "SOUTH-DC"))).Json();
        Assert.Equal(HttpStatusCode.NotFound, (await planner.GetAsync($"/api/v1/shipment-imports/{southImport.GetProperty("importId").GetString()}")).StatusCode);
    }

    [Fact]
    public async Task Another_organization_sees_and_reaches_nothing()
    {
        var admin = await factory.ClientFor("admin.a");
        var adminB = await factory.ClientFor("admin.b");
        var ext = Ext();
        var created = await ItemOf(await admin.PostJson("/api/v1/shipments", Manual(ext)), "Created", HttpStatusCode.Created);
        var id = created.GetProperty("shipmentId").GetString();

        Assert.Empty(await ShipmentsByExt(adminB, ext));
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/v1/shipments/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/v1/shipment-imports/{created.GetProperty("importId").GetString()}")).StatusCode);
        Assert.DoesNotContain(ext, await (await adminB.GetAsync("/api/v1/shipments/export")).Content.ReadAsStringAsync());

        // B submitting an A site is the same "unresolved site" answer, and B's own site works
        var wrong = await ItemOf(await adminB.PostJson("/api/v1/shipments", Manual(Ext(), site: "NORTH-DC")), "MappingRequired", HttpStatusCode.BadRequest);
        Assert.Equal("ORIGIN_SITE_UNRESOLVED", FirstReason(wrong));
        await ItemOf(await adminB.PostJson("/api/v1/shipments", Manual(ext, site: "CB-HUB")), "Created", HttpStatusCode.Created);
        Assert.Equal(1, (await ShipmentsByExt(admin, ext)).Count);   // A still sees only its own
    }

    [Fact]
    public async Task Auditor_reads_but_cannot_write_and_a_driver_has_no_access()
    {
        var ext = Ext();
        await (await factory.ClientFor("admin.a")).PostJson("/api/v1/shipments", Manual(ext));

        var auditor = await factory.ClientFor("auditor.a");
        Assert.Single(await ShipmentsByExt(auditor, ext));
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostJson("/api/v1/shipments", Manual(Ext()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostCsv(auditor, Csv(Row(Ext())))).StatusCode);

        var driver = await factory.ClientFor("driver.north");
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.GetAsync("/api/v1/shipments")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.PostJson("/api/v1/shipments", Manual(Ext()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.GetAsync("/api/v1/shipment-imports")).StatusCode);

        var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/shipments")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostJson("/api/v1/shipments", Manual(Ext()))).StatusCode);
    }

    [Fact]
    public async Task Lists_counts_and_exports_use_the_same_scope_and_paging_is_stable()
    {
        var admin = await factory.ClientFor("admin.a");
        var planner = await factory.ClientFor("planner.north");
        var south = Ext();
        for (var i = 0; i < 3; i++) await admin.PostJson("/api/v1/shipments", Manual(Ext()));
        await admin.PostJson("/api/v1/shipments", Manual(south, site: "SOUTH-DC"));

        var list = await (await planner.GetAsync("/api/v1/shipments?pageSize=200")).Json();
        var expected = await factory.QueryDb(async db =>
        {
            var north = await db.Sites.Where(s => s.Code == "NORTH-DC").Select(s => s.Id).SingleAsync();
            return await db.Shipments.CountAsync(s => s.OriginSiteId == north);
        });
        Assert.Equal(expected, list.GetProperty("total").GetInt32());
        Assert.Equal(expected, list.GetProperty("items").GetArrayLength());
        Assert.DoesNotContain(list.GetProperty("items").EnumerateArray(), s => s.GetProperty("originSiteCode").GetString() == "SOUTH-DC");

        var export = await (await planner.GetAsync("/api/v1/shipments/export")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(south, export);
        Assert.DoesNotContain("SOUTH-DC", export);

        // page by page, one at a time: no repeats, no gaps
        var seen = new List<string>();
        for (var page = 1; page <= expected; page++)
        {
            var one = await (await planner.GetAsync($"/api/v1/shipments?page={page}&pageSize=1")).Json();
            seen.Add(one.GetProperty("items")[0].GetProperty("id").GetString()!);
        }
        Assert.Equal(expected, seen.Distinct().Count());
        Assert.Equal(200, (await (await planner.GetAsync("/api/v1/shipments?pageSize=100000")).Json()).GetProperty("pageSize").GetInt32());
    }

    [Fact]
    public async Task Exports_neutralize_spreadsheet_formulas()
    {
        var admin = await factory.ClientFor("admin.a");
        var ext = Ext();
        await ItemOf(await admin.PostJson("/api/v1/shipments", Manual(ext, dest: "=HYPERLINK(\"http://x\")")), "Created", HttpStatusCode.Created);
        var export = await (await admin.GetAsync("/api/v1/shipments/export")).Content.ReadAsStringAsync();
        Assert.Contains("'=HYPERLINK", export);
    }

    // ---------------------------------------------------------------- atomic, concurrent, and database-enforced

    [Fact]
    public async Task Eight_simultaneous_identical_submissions_create_exactly_one_shipment()
    {
        var admin = await factory.ClientFor("admin.a");
        var ext = Ext();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            var r = await admin.PostJson("/api/v1/shipments", Manual(ext));
            return (await r.Json()).GetProperty("outcome").GetString();
        }));

        Assert.Equal(1, results.Count(o => o == "Created"));
        Assert.Equal(7, results.Count(o => o == "Replay"));
        Assert.Equal(1, await ShipmentCount(ext));
        Assert.Equal(1, await RevisionCount(ext));
        Assert.Equal("10", Qty(Assert.Single(await ShipmentsByExt(admin, ext))));
    }

    [Fact]
    public async Task Simultaneous_different_revisions_end_on_the_newest()
    {
        var admin = await factory.ClientFor("admin.a");
        var ext = Ext();
        await admin.PostJson("/api/v1/shipments", Manual(ext));
        var results = await Task.WhenAll(new[] { "2", "3" }.Select(async rev =>
        {
            var r = await admin.PostJson("/api/v1/shipments", Manual(ext, rev: rev, qty: rev == "2" ? "20" : "30"));
            return (await r.Json()).GetProperty("outcome").GetString();
        }));

        Assert.All(results, o => Assert.Contains(o, new[] { "Revised", "Held" }));
        var s = Assert.Single(await ShipmentsByExt(admin, ext));
        Assert.Equal("3", s.GetProperty("currentSourceRevision").GetString());
        Assert.Equal("30", Qty(s));
    }

    [Fact]
    public async Task Rejected_input_changes_no_shipment_and_writes_no_shipment_audit()
    {
        var admin = await factory.ClientFor("admin.a");
        var ext = Ext();
        var before = await factory.QueryDb(db => db.Shipments.CountAsync());

        await admin.PostJson("/api/v1/shipments", Manual(ext, qty: "0"));
        await admin.PostJson("/api/v1/shipments", Manual(ext, unit: "PALLET"));

        Assert.Equal(before, await factory.QueryDb(db => db.Shipments.CountAsync()));
        Assert.Equal(0, await factory.QueryDb(db => db.AuditEvents.CountAsync(a => a.Action.StartsWith("shipment.") && a.Reason == ext)));
        // the refusal itself is recorded in the receipt
        Assert.True(await factory.QueryDb(db => db.ShipmentImportItems.CountAsync(i => i.ExternalShipmentId == ext && i.Outcome != "Created")) >= 2);
    }

    [Fact]
    public async Task A_created_shipment_has_its_audit_event_in_the_same_commit()
    {
        var admin = await factory.ClientFor("admin.a");
        var ext = Ext();
        var created = await (await admin.PostJson("/api/v1/shipments", Manual(ext))).Json();
        var id = Guid.Parse(created.GetProperty("shipmentId").GetString()!);

        var audit = await factory.QueryDb(db => db.AuditEvents.Where(a => a.EntityId == id).ToListAsync());
        var e = Assert.Single(audit);
        Assert.Equal("shipment.create", e.Action);
        Assert.Equal("admin.a", e.ActorUserName);
        Assert.NotNull(e.SiteId);
        Assert.False(string.IsNullOrWhiteSpace(e.CorrelationId));
    }

    [Fact]
    public async Task The_database_itself_refuses_a_second_shipment_with_the_same_identity()
    {
        var ext = Ext();
        await factory.RunDb(async db =>
        {
            var org = await db.Organizations.SingleAsync(o => o.Code == "DIST-A");
            var conn = await db.SourceConnections.SingleAsync(c => c.OrganizationId == org.Id && c.Code == "WH1");
            var site = await db.Sites.SingleAsync(s => s.OrganizationId == org.Id && s.Code == "NORTH-DC");
            Shipment Make() => new()
            {
                OrganizationId = org.Id, ConnectionId = conn.Id, ExternalShipmentId = ext, OriginSiteId = site.Id,
                DestinationRef = "STORE-12", CurrentSourceRevision = "1", CurrentRevisionOrder = 1, WindowTimeZone = "Asia/Kolkata",
                WindowStart = DateTimeOffset.UtcNow, WindowEnd = DateTimeOffset.UtcNow.AddHours(4),
                OriginalWindowStart = DateTimeOffset.UtcNow, OriginalWindowEnd = DateTimeOffset.UtcNow.AddHours(4)
            };
            db.Shipments.Add(Make());
            await db.SaveChangesAsync();
            db.Shipments.Add(Make());
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            var pg = Assert.IsType<PostgresException>(ex.InnerException);
            Assert.Equal(PostgresErrorCodes.UniqueViolation, pg.SqlState);
        });
    }

    [Fact]
    public async Task The_database_refuses_a_shipment_in_a_site_of_another_organization()
    {
        await factory.RunDb(async db =>
        {
            var orgA = await db.Organizations.SingleAsync(o => o.Code == "DIST-A");
            var conn = await db.SourceConnections.SingleAsync(c => c.OrganizationId == orgA.Id && c.Code == "WH1");
            var hub = await db.Sites.SingleAsync(s => s.Code == "CB-HUB");
            db.Shipments.Add(new Shipment
            {
                OrganizationId = orgA.Id, ConnectionId = conn.Id, ExternalShipmentId = Ext(), OriginSiteId = hub.Id,
                DestinationRef = "X", CurrentSourceRevision = "1", CurrentRevisionOrder = 1, WindowTimeZone = "Asia/Kolkata",
                WindowStart = DateTimeOffset.UtcNow, WindowEnd = DateTimeOffset.UtcNow.AddHours(1),
                OriginalWindowStart = DateTimeOffset.UtcNow, OriginalWindowEnd = DateTimeOffset.UtcNow.AddHours(1)
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        });
    }

    [Fact]
    public async Task Receipts_list_shows_totals_and_the_row_counts_add_up()
    {
        var admin = await factory.ClientFor("admin.a");
        var import = await (await PostCsv(admin, Csv(Row(Ext()), Row(Ext(), unit: "PALLET"), Row(Ext(), qty: "x")))).Json();
        var c = import.GetProperty("counts");
        var total = c.EnumerateObject().Sum(p => p.Value.GetInt32());
        Assert.Equal(3, total);   // every shipment in the file has a recorded decision

        var detail = await (await admin.GetAsync($"/api/v1/shipment-imports/{import.GetProperty("id").GetString()}")).Json();
        Assert.Equal(3, detail.GetProperty("items").GetArrayLength());
        var list = await (await admin.GetAsync("/api/v1/shipment-imports")).Json();
        Assert.Contains(list.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetString() == import.GetProperty("id").GetString());
    }

    [Fact]
    public async Task Migrations_include_the_intake_tables()
    {
        var tables = await factory.QueryDb(db => db.Database
            .SqlQueryRaw<string>("select table_name as \"Value\" from information_schema.tables where table_schema='public'").ToListAsync());
        foreach (var t in new[] { "shipments", "shipment_lines", "shipment_revisions", "shipment_imports", "shipment_import_items", "source_connections", "unit_mappings" })
            Assert.Contains(t, tables);
        var applied = await factory.QueryDb(db => db.Database.GetAppliedMigrationsAsync());
        Assert.Contains(applied, m => m.EndsWith("_InitialAccessAndMasterData"));
        Assert.Contains(applied, m => m.EndsWith("_P02ShipmentIntake"));
    }
}
