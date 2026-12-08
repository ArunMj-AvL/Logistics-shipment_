using System.Net;
using System.Text.Json;
using Logistics.Core.Domain;
using Logistics.Tests.Support;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Logistics.Tests;

/// <summary>P00 contracts still hold, sign-in rules, and "revocation works on the next request".</summary>
[Collection("api")]
public class AuthAndHealthTests(ApiFactory factory)
{
    [Fact]
    public async Task P00_contracts_and_readiness_are_public()
    {
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);

        var platform = await (await client.GetAsync("/api/v1/platform")).Json();
        Assert.Equal("P00", platform.GetProperty("phase").GetString());
        Assert.Equal("foundation", platform.GetProperty("profile").GetString());
    }

    [Theory]
    [InlineData("/api/v1/me")]
    [InlineData("/api/v1/sites")]
    [InlineData("/api/v1/vehicles")]
    [InlineData("/api/v1/vehicles/export")]
    [InlineData("/api/v1/drivers")]
    [InlineData("/api/v1/memberships")]
    [InlineData("/api/v1/audit-events")]
    public async Task Protected_routes_return_401_without_a_token(string path)
    {
        var response = await factory.CreateClient().GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Bad_credentials_return_401()
    {
        var client = factory.CreateClient();
        var wrong = await client.PostJson("/api/v1/auth/token", new { userName = "admin.a", password = "wrong-password" });
        var unknown = await client.PostJson("/api/v1/auth/token", new { userName = "nobody", password = ApiFactory.SeedPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
    }

    [Fact]
    public async Task Stored_passwords_are_hashes_not_plain_text()
    {
        var hash = await factory.QueryDb(db =>
            db.UserAccounts.Where(u => u.UserName == "admin.a").Select(u => u.PasswordHash).SingleAsync());
        Assert.NotEqual(ApiFactory.SeedPassword, hash);
        Assert.DoesNotContain(ApiFactory.SeedPassword, hash);
        Assert.True(hash.Length > 40);
    }

    [Fact]
    public async Task Token_carries_only_the_user_id_never_permissions()
    {
        var response = await factory.CreateClient().PostJson("/api/v1/auth/token",
            new { userName = "admin.a", password = ApiFactory.SeedPassword });
        var token = (await response.Json()).GetProperty("accessToken").GetString()!;

        var payload = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
        using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
        var names = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();

        Assert.Contains("sub", names);
        foreach (var forbidden in new[] { "role", "roles", "org", "organization", "site", "sites", "membership", "permissions" })
            Assert.DoesNotContain(forbidden, names);
    }

    [Fact]
    public async Task Token_endpoint_does_not_exist_in_Production()
    {
        using var production = factory.WithWebHostBuilder(b => b.UseEnvironment("Production"));
        var response = await production.CreateClient().PostJson("/api/v1/auth/token",
            new { userName = "admin.a", password = ApiFactory.SeedPassword });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Revoked_membership_stops_working_on_the_very_next_request()
    {
        var temp = await factory.CreateTempUser(Roles.ReadOnlyAuditor);
        var user = await factory.ClientFor(temp);          // same token is reused below
        var admin = await factory.ClientFor("admin.a");

        Assert.Equal(HttpStatusCode.OK, (await user.GetAsync("/api/v1/vehicles")).StatusCode);

        var membership = (await admin.Items("/api/v1/memberships"))
            .Single(m => m.GetProperty("userName").GetString() == temp);
        var revoke = await admin.PostJson($"/api/v1/memberships/{membership.GetProperty("id").GetString()}/revoke",
            new { expectedVersion = membership.GetProperty("version").GetInt64(), reason = "test revocation" });
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);

        // Same token, next request: the grant is gone.
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/v1/vehicles")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task Disabled_account_is_rejected_on_the_next_request()
    {
        var temp = await factory.CreateTempUser(Roles.ReadOnlyAuditor);
        var user = await factory.ClientFor(temp);
        Assert.Equal(HttpStatusCode.OK, (await user.GetAsync("/api/v1/vehicles")).StatusCode);

        await factory.RunDb(async db =>
        {
            var account = await db.UserAccounts.SingleAsync(u => u.UserName == temp);
            account.IsEnabled = false;
            await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await user.GetAsync("/api/v1/vehicles")).StatusCode);
    }

    [Fact]
    public async Task Me_shows_only_the_callers_own_scope()
    {
        var planner = await (await (await factory.ClientFor("planner.north")).GetAsync("/api/v1/me")).Json();
        var membership = planner.GetProperty("memberships").EnumerateArray().Single();
        Assert.Equal("DIST-A", membership.GetProperty("organization").GetString());
        Assert.Equal("PlannerDispatcher", membership.GetProperty("role").GetString());
        Assert.False(membership.GetProperty("allSites").GetBoolean());
        Assert.Equal(new[] { "NORTH-DC" }, membership.GetProperty("sites").EnumerateArray().Select(s => s.GetString()).ToArray());
    }
}
