using System.Net;
using Logistics.Core.Domain;
using Logistics.Tests.Support;

namespace Logistics.Tests;

/// <summary>Organization and site isolation across queries, commands, counts and exports, plus role rules.</summary>
[Collection("api")]
public class IsolationAndRoleTests(ApiFactory factory)
{
    // ---- fixtures

    [Fact]
    public async Task Seed_fixtures_have_the_expected_shape()
    {
        var admin = await factory.ClientFor("admin.a");
        var vehicles = await admin.Items("/api/v1/vehicles");

        var n01 = vehicles.Single(v => v.GetProperty("code").GetString() == "VAN-N01");
        Assert.True(n01.GetProperty("isActive").GetBoolean());
        Assert.Equal("CASE", n01.GetProperty("capacityUnit").GetString());
        Assert.Equal(10m, n01.GetProperty("capacityQuantity").GetDecimal());
        Assert.Equal("NORTH-DC", n01.GetProperty("siteCode").GetString());

        Assert.False(vehicles.Single(v => v.GetProperty("code").GetString() == "VAN-N02").GetProperty("isActive").GetBoolean());
        Assert.Equal("SOUTH-DC", vehicles.Single(v => v.GetProperty("code").GetString() == "VAN-S01").GetProperty("siteCode").GetString());
    }

    // ---- isolation

    [Fact]
    public async Task Lists_are_limited_to_the_callers_scope_and_counts_match()
    {
        var expected = new Dictionary<string, string[]>
        {
            ["admin.a"] = new[] { "NORTH-DC", "SOUTH-DC" },
            ["auditor.a"] = new[] { "NORTH-DC", "SOUTH-DC" },
            ["planner.north"] = new[] { "NORTH-DC" },
            ["admin.b"] = new[] { "CB-HUB" }
        };

        foreach (var (user, sites) in expected)
        {
            var client = await factory.ClientFor(user);
            var json = await (await client.GetAsync("/api/v1/vehicles")).Json();
            var items = json.GetProperty("items").EnumerateArray().ToList();

            Assert.Equal(items.Count, json.GetProperty("total").GetInt32());   // the count is scoped too
            Assert.All(items, i => Assert.Contains(i.GetProperty("siteCode").GetString(), sites));
        }
    }

    [Fact]
    public async Task Another_organization_cannot_read_or_change_a_record_it_cannot_see()
    {
        var admin = await factory.ClientFor("admin.a");
        var other = await factory.ClientFor("admin.b");
        var vehicleId = await admin.IdOf("/api/v1/vehicles", "VAN-N01");
        var driverId = await admin.IdOf("/api/v1/drivers", "DRV-N01");
        var northSite = await admin.IdOf("/api/v1/sites", "NORTH-DC");

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/vehicles/{vehicleId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/drivers/{driverId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/sites/{northSite}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PatchJson($"/api/v1/vehicles/{vehicleId}",
            new { expectedVersion = 1, description = "hacked" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostJson($"/api/v1/vehicles/{vehicleId}/deactivate",
            new { expectedVersion = 1, reason = "hacked" })).StatusCode);
        // Creating inside another organization's site looks the same as a site that does not exist.
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostJson("/api/v1/vehicles",
            new { siteId = northSite, code = Rest.NewCode(), description = "x", capacityQuantity = 5 })).StatusCode);
        // A missing record gives the identical answer.
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/vehicles/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Filtering_by_a_site_outside_the_scope_returns_nothing()
    {
        var admin = await factory.ClientFor("admin.a");
        var other = await factory.ClientFor("admin.b");
        var northSite = await admin.IdOf("/api/v1/sites", "NORTH-DC");

        var json = await (await other.GetAsync($"/api/v1/vehicles?siteId={northSite}")).Json();
        Assert.Equal(0, json.GetProperty("total").GetInt32());
        Assert.Empty(json.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Exports_contain_only_rows_in_scope()
    {
        var planner = await factory.ClientFor("planner.north");
        var csv = await (await planner.GetAsync("/api/v1/vehicles/export")).Content.ReadAsStringAsync();
        Assert.Contains("VAN-N01", csv);
        Assert.DoesNotContain("VAN-S01", csv);
        Assert.DoesNotContain("VAN-B01", csv);

        var driversCsv = await (await planner.GetAsync("/api/v1/drivers/export")).Content.ReadAsStringAsync();
        Assert.Contains("DRV-N01", driversCsv);
        Assert.DoesNotContain("DRV-S01", driversCsv);
        Assert.DoesNotContain("DRV-B01", driversCsv);

        var other = await factory.ClientFor("admin.b");
        var otherCsv = await (await other.GetAsync("/api/v1/vehicles/export")).Content.ReadAsStringAsync();
        Assert.Contains("VAN-B01", otherCsv);
        Assert.DoesNotContain("VAN-N01", otherCsv);
    }

    [Fact]
    public async Task Sites_and_site_details_follow_the_same_scope()
    {
        var planner = await factory.ClientFor("planner.north");
        var sites = await planner.Items("/api/v1/sites");
        Assert.Equal(new[] { "NORTH-DC" }, sites.Select(s => s.GetProperty("code").GetString()).ToArray());

        var admin = await factory.ClientFor("admin.a");
        var southId = await admin.IdOf("/api/v1/sites", "SOUTH-DC");
        Assert.Equal(HttpStatusCode.NotFound, (await planner.GetAsync($"/api/v1/sites/{southId}")).StatusCode);

        var northId = await admin.IdOf("/api/v1/sites", "NORTH-DC");
        var detail = await (await planner.GetAsync($"/api/v1/sites/{northId}")).Json();
        Assert.Equal(5, detail.GetProperty("operatingHours").GetArrayLength());
    }

    [Fact]
    public async Task Audit_events_are_scoped_to_the_organization()
    {
        var admin = await factory.ClientFor("admin.a");
        var northSite = await admin.IdOf("/api/v1/sites", "NORTH-DC");
        var vehicle = await admin.CreateVehicle(northSite);
        var id = vehicle.GetProperty("id").GetString();

        var other = await factory.ClientFor("admin.b");
        var seenByOther = await (await other.GetAsync($"/api/v1/audit-events?entityId={id}")).Json();
        Assert.Equal(0, seenByOther.GetProperty("total").GetInt32());

        var auditor = await factory.ClientFor("auditor.a");
        var seenByAuditor = await (await auditor.GetAsync($"/api/v1/audit-events?entityId={id}")).Json();
        Assert.Equal(1, seenByAuditor.GetProperty("total").GetInt32());
    }

    // ---- roles

    [Fact]
    public async Task Auditor_is_read_only()
    {
        var auditor = await factory.ClientFor("auditor.a");
        var admin = await factory.ClientFor("admin.a");
        var vehicleId = await admin.IdOf("/api/v1/vehicles", "VAN-N01");
        var driverId = await admin.IdOf("/api/v1/drivers", "DRV-N01");
        var northSite = await admin.IdOf("/api/v1/sites", "NORTH-DC");

        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync($"/api/v1/vehicles/{vehicleId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PatchJson($"/api/v1/vehicles/{vehicleId}",
            new { expectedVersion = 1, description = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostJson($"/api/v1/vehicles/{vehicleId}/deactivate",
            new { expectedVersion = 1, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostJson("/api/v1/vehicles",
            new { siteId = northSite, code = Rest.NewCode(), description = "x", capacityQuantity = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostJson("/api/v1/drivers",
            new { siteId = northSite, code = Rest.NewCode(), fullName = "Synthetic Person" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PatchJson($"/api/v1/drivers/{driverId}",
            new { expectedVersion = 1, fullName = "Changed" })).StatusCode);
    }

    [Fact]
    public async Task Planner_works_inside_their_site_but_not_outside_it()
    {
        var planner = await factory.ClientFor("planner.north");
        var admin = await factory.ClientFor("admin.a");
        var northSite = await admin.IdOf("/api/v1/sites", "NORTH-DC");
        var southSite = await admin.IdOf("/api/v1/sites", "SOUTH-DC");
        var southVehicle = await admin.IdOf("/api/v1/vehicles", "VAN-S01");

        var created = await planner.PostJson("/api/v1/vehicles",
            new { siteId = northSite, code = Rest.NewCode(), description = "Planner van", capacityQuantity = 8 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await planner.PostJson("/api/v1/vehicles",
            new { siteId = southSite, code = Rest.NewCode(), description = "x", capacityQuantity = 8 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.GetAsync($"/api/v1/vehicles/{southVehicle}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.PatchJson($"/api/v1/vehicles/{southVehicle}",
            new { expectedVersion = 1, description = "x" })).StatusCode);
    }

    [Fact]
    public async Task Planner_cannot_manage_sites_memberships_or_read_audit()
    {
        var planner = await factory.ClientFor("planner.north");
        var admin = await factory.ClientFor("admin.a");
        var northSite = (await admin.Items("/api/v1/sites")).Single(s => s.GetProperty("code").GetString() == "NORTH-DC");
        var orgId = northSite.GetProperty("organizationId").GetString();
        var northId = northSite.GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.Forbidden, (await planner.PostJson("/api/v1/sites",
            new { organizationId = orgId, code = Rest.NewCode(), name = "New", timeZoneId = "Asia/Kolkata" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await planner.PatchJson($"/api/v1/sites/{northId}",
            new { expectedVersion = 1, name = "Renamed" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await planner.GetAsync("/api/v1/memberships")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await planner.GetAsync("/api/v1/audit-events")).StatusCode);
    }

    [Fact]
    public async Task Restricted_driver_sees_only_their_own_driver_record()
    {
        var driver = await factory.ClientFor("driver.north");
        var admin = await factory.ClientFor("admin.a");
        var ownId = await admin.IdOf("/api/v1/drivers", "DRV-N01");
        var sameSiteOther = await admin.IdOf("/api/v1/drivers", "DRV-N02");
        var otherSite = await admin.IdOf("/api/v1/drivers", "DRV-S01");
        var vehicleId = await admin.IdOf("/api/v1/vehicles", "VAN-N01");

        var list = await driver.Items("/api/v1/drivers");
        Assert.Equal(new[] { "DRV-N01" }, list.Select(d => d.GetProperty("code").GetString()).ToArray());

        Assert.Equal(HttpStatusCode.OK, (await driver.GetAsync($"/api/v1/drivers/{ownId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await driver.GetAsync($"/api/v1/drivers/{sameSiteOther}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await driver.GetAsync($"/api/v1/drivers/{otherSite}")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await driver.GetAsync("/api/v1/vehicles")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.GetAsync($"/api/v1/vehicles/{vehicleId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.GetAsync("/api/v1/drivers/export")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.GetAsync("/api/v1/audit-events")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.PatchJson($"/api/v1/drivers/{ownId}",
            new { expectedVersion = 1, fullName = "Changed" })).StatusCode);
    }

    [Fact]
    public async Task Membership_rules_hold()
    {
        var admin = await factory.ClientFor("admin.a");
        var other = await factory.ClientFor("admin.b");
        var orgA = (await admin.Items("/api/v1/sites")).First().GetProperty("organizationId").GetString();
        var orgB = (await other.Items("/api/v1/sites")).First().GetProperty("organizationId").GetString();
        var hubSite = await other.IdOf("/api/v1/sites", "CB-HUB");

        // An administrator of A cannot manage memberships of B (hidden, so 404).
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostJson("/api/v1/memberships",
            new { userName = "driver.north", organizationId = orgB, role = Roles.PlannerDispatcher, allSites = true })).StatusCode);

        // A site of another organization is rejected.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostJson("/api/v1/memberships",
            new { userName = "driver.north", organizationId = orgA, role = Roles.PlannerDispatcher, allSites = false, siteIds = new[] { hubSite } })).StatusCode);

        // An unknown role is rejected.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostJson("/api/v1/memberships",
            new { userName = "driver.north", organizationId = orgA, role = "Superuser", allSites = true })).StatusCode);

        // Only one active membership per user per organization.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostJson("/api/v1/memberships",
            new { userName = "planner.north", organizationId = orgA, role = Roles.PlannerDispatcher, allSites = true })).StatusCode);

        // A planner may not list memberships; an administrator may not revoke their own.
        var own = (await admin.Items("/api/v1/memberships")).Single(m => m.GetProperty("userName").GetString() == "admin.a");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostJson($"/api/v1/memberships/{own.GetProperty("id").GetString()}/revoke",
            new { expectedVersion = own.GetProperty("version").GetInt64(), reason = "self" })).StatusCode);
    }
}
