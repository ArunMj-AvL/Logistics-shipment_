using System.Net;
using Logistics.Core.Domain;
using Logistics.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Logistics.Tests;

/// <summary>Versioning, conflicts, audit, rejected writes, and the database's own guarantees.</summary>
[Collection("api")]
public class ChangeRuleAndDatabaseTests(ApiFactory factory)
{
    private async Task<(HttpClient Admin, Guid NorthSite)> AdminAndNorth()
    {
        var admin = await factory.ClientFor("admin.a");
        return (admin, await admin.IdOf("/api/v1/sites", "NORTH-DC"));
    }

    private Task<int> AuditCount() => factory.QueryDb(db => db.AuditEvents.CountAsync());

    [Fact]
    public async Task Create_writes_the_change_and_its_audit_event_together()
    {
        var (admin, north) = await AdminAndNorth();
        var vehicle = await admin.CreateVehicle(north);
        var id = vehicle.GetProperty("id").GetString();

        var events = await admin.Items($"/api/v1/audit-events?entityId={id}");
        var single = Assert.Single(events);
        Assert.Equal("vehicle.create", single.GetProperty("action").GetString());
        Assert.Equal("admin.a", single.GetProperty("actorUserName").GetString());
        Assert.Equal(1, single.GetProperty("entityVersion").GetInt64());
        Assert.False(string.IsNullOrWhiteSpace(single.GetProperty("correlationId").GetString()));
    }

    [Fact]
    public async Task Stale_version_gives_409_and_leaves_the_record_and_audit_unchanged()
    {
        var (admin, north) = await AdminAndNorth();
        var vehicle = await admin.CreateVehicle(north, description: "first");
        var id = vehicle.GetProperty("id").GetString();

        var ok = await admin.PatchJson($"/api/v1/vehicles/{id}", new { expectedVersion = 1, description = "second" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var before = await AuditCount();
        var stale = await admin.PatchJson($"/api/v1/vehicles/{id}", new { expectedVersion = 1, description = "third" });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var now = await (await admin.GetAsync($"/api/v1/vehicles/{id}")).Json();
        Assert.Equal("second", now.GetProperty("description").GetString());
        Assert.Equal(2, now.GetProperty("version").GetInt64());
        Assert.Equal(before, await AuditCount());
    }

    [Fact]
    public async Task Rejected_writes_leave_no_audit_events()
    {
        var (admin, north) = await AdminAndNorth();
        var planner = await factory.ClientFor("planner.north");
        var auditor = await factory.ClientFor("auditor.a");
        var vehicle = await admin.CreateVehicle(north, code: Rest.NewCode());
        var id = vehicle.GetProperty("id").GetString();
        var code = vehicle.GetProperty("code").GetString();

        var before = await AuditCount();

        // 400, 400, 403, 404, 409, 409: none of these may write an audit event or change state.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostJson("/api/v1/vehicles",
            new { siteId = north, code = "bad code", description = "x", capacityQuantity = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostJson("/api/v1/vehicles",
            new { siteId = north, code = Rest.NewCode(), description = "x", capacityQuantity = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostJson($"/api/v1/vehicles/{id}/deactivate",
            new { expectedVersion = 1, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.GetAsync($"/api/v1/vehicles/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostJson("/api/v1/vehicles",
            new { siteId = north, code, description = "duplicate", capacityQuantity = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostJson($"/api/v1/vehicles/{id}/deactivate",
            new { expectedVersion = 99, reason = "wrong version" })).StatusCode);

        Assert.Equal(before, await AuditCount());
        var unchanged = await (await admin.GetAsync($"/api/v1/vehicles/{id}")).Json();
        Assert.True(unchanged.GetProperty("isActive").GetBoolean());
        Assert.Equal(1, unchanged.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task Status_changes_need_a_reason_and_the_reason_is_audited()
    {
        var (admin, north) = await AdminAndNorth();
        var vehicle = await admin.CreateVehicle(north);
        var id = vehicle.GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostJson($"/api/v1/vehicles/{id}/deactivate",
            new { expectedVersion = 1 })).StatusCode);

        var done = await admin.PostJson($"/api/v1/vehicles/{id}/deactivate",
            new { expectedVersion = 1, reason = "Out of service for repair" });
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.False((await done.Json()).GetProperty("isActive").GetBoolean());

        // Already inactive is a conflict, not a silent success.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostJson($"/api/v1/vehicles/{id}/deactivate",
            new { expectedVersion = 2, reason = "again" })).StatusCode);

        var events = await admin.Items($"/api/v1/audit-events?entityId={id}");
        var deactivate = events.Single(e => e.GetProperty("action").GetString() == "vehicle.deactivate");
        Assert.Equal("Out of service for repair", deactivate.GetProperty("reason").GetString());
        Assert.Equal(2, deactivate.GetProperty("entityVersion").GetInt64());
    }

    [Fact]
    public async Task Two_changes_with_the_same_version_let_exactly_one_win()
    {
        var (admin, north) = await AdminAndNorth();
        var vehicle = await admin.CreateVehicle(north);
        var id = vehicle.GetProperty("id").GetString();

        var attempts = Enumerable.Range(0, 2).Select(i => admin.PatchJson($"/api/v1/vehicles/{id}",
            new { expectedVersion = 1, description = $"racer {i}" })).ToArray();
        var results = await Task.WhenAll(attempts);

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        var events = await admin.Items($"/api/v1/audit-events?entityId={id}");
        Assert.Equal(2, events.Count);   // create + exactly one update
    }

    [Fact]
    public async Task Duplicate_codes_and_inactive_sites_are_rejected_with_409()
    {
        var (admin, north) = await AdminAndNorth();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostJson("/api/v1/vehicles",
            new { siteId = north, code = "VAN-N01", description = "dup", capacityQuantity = 5 })).StatusCode);

        // A site that still has active vehicles or drivers cannot be deactivated.
        var site = await (await admin.GetAsync($"/api/v1/sites/{north}")).Json();
        var version = site.GetProperty("site").GetProperty("version").GetInt64();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostJson($"/api/v1/sites/{north}/deactivate",
            new { expectedVersion = version, reason = "should be refused" })).StatusCode);
    }

    [Fact]
    public async Task Inactive_vehicles_stay_listed_and_can_be_filtered()
    {
        var admin = await factory.ClientFor("admin.a");
        var inactive = await admin.Items("/api/v1/vehicles?active=false");
        Assert.Contains(inactive, v => v.GetProperty("code").GetString() == "VAN-N02");
        Assert.DoesNotContain(inactive, v => v.GetProperty("code").GetString() == "VAN-N01");
    }

    [Fact]
    public async Task Audit_events_cannot_be_changed_or_deleted_through_the_api()
    {
        var (admin, _) = await AdminAndNorth();
        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete, HttpMethod.Post })
        {
            foreach (var path in new[] { "/api/v1/audit-events", "/api/v1/audit-events/1" })
            {
                var response = await admin.SendAsync(new HttpRequestMessage(method, path) { Content = Rest.Body(new { }) });
                Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
                    $"{method} {path} returned {(int)response.StatusCode}");
            }
        }
    }

    [Fact]
    public async Task Exports_neutralize_spreadsheet_formulas()
    {
        var (admin, north) = await AdminAndNorth();
        var vehicle = await admin.CreateVehicle(north, description: "=1+1");
        var csv = await (await admin.GetAsync("/api/v1/vehicles/export")).Content.ReadAsStringAsync();
        Assert.Contains("'=1+1", csv);
        Assert.DoesNotContain(",=1+1,", csv);
        Assert.NotNull(vehicle.GetProperty("id").GetString());
    }

    // ---- database guarantees (checked directly, not through the API)

    [Fact]
    public async Task A_clean_database_was_built_from_the_explicit_migrations()
    {
        await factory.RunDb(async db =>
        {
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Contains(await db.Database.GetAppliedMigrationsAsync(), m => m.EndsWith("InitialAccessAndMasterData"));
        });
    }

    [Fact]
    public async Task The_database_itself_refuses_a_vehicle_in_a_site_of_another_organization()
    {
        await factory.RunDb(async db =>
        {
            var orgB = await db.Organizations.SingleAsync(o => o.Code == "CARRIER-B");
            var siteA = await db.Sites.SingleAsync(s => s.Code == "NORTH-DC");
            db.Vehicles.Add(new Vehicle
            {
                OrganizationId = orgB.Id, SiteId = siteA.Id, Code = Rest.NewCode(),
                Description = "cross-organization", CapacityQuantity = 1
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        });
    }

    [Fact]
    public async Task The_database_itself_allows_only_one_active_membership_per_user_and_organization()
    {
        await factory.RunDb(async db =>
        {
            var user = await db.UserAccounts.SingleAsync(u => u.UserName == "planner.north");
            var org = await db.Organizations.SingleAsync(o => o.Code == "DIST-A");
            db.Memberships.Add(new Membership
            {
                UserAccountId = user.Id, OrganizationId = org.Id, Role = Roles.ReadOnlyAuditor, AllSites = true
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        });
    }
}
