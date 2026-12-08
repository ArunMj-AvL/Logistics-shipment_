using System.Net.Http.Headers;
using Logistics.Core.Data;
using Logistics.Core.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Logistics.Tests.Support;

/// <summary>
/// Starts the real application against a REAL PostgreSQL database named logistics_test.
/// The database is dropped and rebuilt from the migrations every time the tests start,
/// so every run also proves that a clean database can be migrated and seeded.
/// Uses the server from ConnectionStrings__Default (load your .env first). Never touches the "logistics" database.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    // Test-only synthetic values. They are not secrets and are never used outside the tests.
    public const string SeedPassword = "Test-Only-Password-1";
    public const string SigningKey = "test-only-signing-key-0123456789-abcdef";
    public const string TestDatabase = "logistics_test";

    public ApiFactory()
    {
        var baseConnection = Environment.GetEnvironmentVariable("ConnectionStrings__Default")
            ?? throw new InvalidOperationException(
                "ConnectionStrings__Default is not set. Load your .env file in this PowerShell window first.");

        var admin = new NpgsqlConnectionStringBuilder(baseConnection) { Database = "postgres" }.ConnectionString;
        var test = new NpgsqlConnectionStringBuilder(baseConnection) { Database = TestDatabase }.ConnectionString;

        RebuildDatabase(admin, test);

        // The application reads its settings from the environment, exactly as it does in real use.
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", test);
        Environment.SetEnvironmentVariable("JWT_SIGNING_KEY", SigningKey);
        Environment.SetEnvironmentVariable("SEED_USER_PASSWORD", SeedPassword);
    }

    private static void RebuildDatabase(string adminConnection, string testConnection)
    {
        NpgsqlConnection.ClearAllPools();
        using (var admin = new NpgsqlConnection(adminConnection))
        {
            admin.Open();
            using var cmd = admin.CreateCommand();
            cmd.CommandText = $"DROP DATABASE IF EXISTS {TestDatabase} WITH (FORCE)";
            cmd.ExecuteNonQuery();
            cmd.CommandText = $"CREATE DATABASE {TestDatabase}";
            cmd.ExecuteNonQuery();
        }

        var options = new DbContextOptionsBuilder<LogisticsDbContext>().UseNpgsql(testConnection).Options;
        using var db = new LogisticsDbContext(options);
        db.Database.Migrate();   // the explicit migrations, applied to an empty database
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseEnvironment("Testing");

    /// <summary>An HTTP client that is signed in as the given synthetic user.</summary>
    public async Task<HttpClient> ClientFor(string userName, string password = SeedPassword)
    {
        var client = CreateClient();
        var response = await client.PostAsync("/api/v1/auth/token", Rest.Body(new { userName, password }));
        response.EnsureSuccessStatusCode();
        var token = (await response.Json()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public async Task RunDb(Func<LogisticsDbContext, Task> work)
    {
        await using var scope = Services.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<LogisticsDbContext>());
    }

    public async Task<T> QueryDb<T>(Func<LogisticsDbContext, Task<T>> work)
    {
        await using var scope = Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<LogisticsDbContext>());
    }

    /// <summary>Creates a throw-away user with one membership, so tests never disturb the shared fixtures.</summary>
    public async Task<string> CreateTempUser(string role, string orgCode = "DIST-A", params string[] limitedToSiteCodes)
    {
        var userName = "temp." + Guid.NewGuid().ToString("N")[..8];
        await RunDb(async db =>
        {
            var org = await db.Organizations.SingleAsync(o => o.Code == orgCode);
            var user = new UserAccount { UserName = userName, DisplayName = "Temporary test user" };
            user.PasswordHash = new PasswordHasher<UserAccount>().HashPassword(user, SeedPassword);
            var membership = new Membership
            {
                UserAccountId = user.Id, OrganizationId = org.Id, Role = role,
                AllSites = limitedToSiteCodes.Length == 0
            };
            foreach (var code in limitedToSiteCodes)
            {
                var site = await db.Sites.SingleAsync(s => s.OrganizationId == org.Id && s.Code == code);
                membership.Sites.Add(new MembershipSite { SiteId = site.Id, OrganizationId = org.Id });
            }
            db.UserAccounts.Add(user);
            db.Memberships.Add(membership);
            await db.SaveChangesAsync();
        });
        return userName;
    }
}

[CollectionDefinition("api")]
public sealed class ApiCollection : ICollectionFixture<ApiFactory> { }
