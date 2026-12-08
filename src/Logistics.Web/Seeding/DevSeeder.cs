using Logistics.Core.Data;
using Logistics.Core.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Logistics.Web.Seeding;

/// <summary>
/// Synthetic development and test data. Every name, code and user here is invented.
/// Runs only in Development and Testing, and only when the database has no organizations yet.
/// All users get the password from SEED_USER_PASSWORD, stored as a hash.
/// </summary>
public static class DevSeeder
{
    public static async Task SeedAsync(LogisticsDbContext db, string password, CancellationToken ct = default)
    {
        if (await db.Organizations.AnyAsync(ct)) return;

        var hasher = new PasswordHasher<UserAccount>();

        UserAccount NewUser(string userName, string displayName)
        {
            var u = new UserAccount { Id = Guid.NewGuid(), UserName = userName, DisplayName = displayName };
            u.PasswordHash = hasher.HashPassword(u, password);
            return u;
        }

        Membership NewGrant(UserAccount user, Organization org, string role, params Site[] limitedTo) => new()
        {
            Id = Guid.NewGuid(),
            UserAccountId = user.Id,
            OrganizationId = org.Id,
            Role = role,
            AllSites = limitedTo.Length == 0,
            Sites = limitedTo.Select(s => new MembershipSite { SiteId = s.Id, OrganizationId = org.Id }).ToList()
        };

        Vehicle NewVehicle(Organization o, Site s, string code, string text, decimal cases, bool active) => new()
        {
            Id = Guid.NewGuid(), OrganizationId = o.Id, SiteId = s.Id, Code = code, Description = text,
            CapacityUnit = "CASE", CapacityQuantity = cases, IsActive = active
        };

        Driver NewDriver(Organization o, Site s, string code, string name, bool active, UserAccount? login = null) => new()
        {
            Id = Guid.NewGuid(), OrganizationId = o.Id, SiteId = s.Id, Code = code, FullName = name,
            IsActive = active, UserAccountId = login?.Id
        };

        // Organizations and sites
        var distA = new Organization { Id = Guid.NewGuid(), Code = "DIST-A", Name = "Synthetic Distributor A" };
        var carrierB = new Organization { Id = Guid.NewGuid(), Code = "CARRIER-B", Name = "Synthetic Carrier B" };

        Site NewSite(Organization o, string code, string name) => new()
        {
            Id = Guid.NewGuid(), OrganizationId = o.Id, Code = code, Name = name, TimeZoneId = "Asia/Kolkata"
        };

        var north = NewSite(distA, "NORTH-DC", "North Distribution Centre");
        var south = NewSite(distA, "SOUTH-DC", "South Distribution Centre");
        var hub = NewSite(carrierB, "CB-HUB", "Carrier B Hub");

        // One synthetic user per role, plus an administrator for the second organization
        var adminA = NewUser("admin.a", "Synthetic Admin A");
        var plannerNorth = NewUser("planner.north", "Synthetic Planner North");
        var driverNorth = NewUser("driver.north", "Synthetic Driver North");
        var auditorA = NewUser("auditor.a", "Synthetic Auditor A");
        var adminB = NewUser("admin.b", "Synthetic Admin B");

        db.Organizations.AddRange(distA, carrierB);
        db.Sites.AddRange(north, south, hub);
        db.UserAccounts.AddRange(adminA, plannerNorth, driverNorth, auditorA, adminB);

        db.Memberships.AddRange(
            NewGrant(adminA, distA, Roles.OrganizationAdministrator),
            NewGrant(plannerNorth, distA, Roles.PlannerDispatcher, north),
            NewGrant(driverNorth, distA, Roles.RestrictedDriver, north),
            NewGrant(auditorA, distA, Roles.ReadOnlyAuditor),
            NewGrant(adminB, carrierB, Roles.OrganizationAdministrator));

        // Vehicles: active and inactive, in different scopes. VAN-N01 holds 10 cases.
        db.Vehicles.AddRange(
            NewVehicle(distA, north, "VAN-N01", "Synthetic van, 10-case capacity", 10, true),
            NewVehicle(distA, north, "VAN-N02", "Synthetic van, retired", 12, false),
            NewVehicle(distA, south, "VAN-S01", "Synthetic van, south", 20, true),
            NewVehicle(carrierB, hub, "VAN-B01", "Synthetic carrier van", 15, true));

        db.Drivers.AddRange(
            NewDriver(distA, north, "DRV-N01", "Synthetic Driver One", true, driverNorth),
            NewDriver(distA, north, "DRV-N02", "Synthetic Driver Two", false),
            NewDriver(distA, south, "DRV-S01", "Synthetic Driver Three", true),
            NewDriver(carrierB, hub, "DRV-B01", "Synthetic Driver Four", true));

        // Opening hours Monday to Friday, 08:00 to 17:00, for every site
        foreach (var (org, site) in new[] { (distA, north), (distA, south), (carrierB, hub) })
        {
            foreach (var day in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
            {
                db.OperatingCalendars.Add(new OperatingCalendar
                {
                    Id = Guid.NewGuid(), OrganizationId = org.Id, SiteId = site.Id, DayOfWeek = day,
                    OpensAt = new TimeOnly(8, 0), ClosesAt = new TimeOnly(17, 0)
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
