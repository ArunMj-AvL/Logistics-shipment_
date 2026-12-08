using System.Globalization;
using System.Security.Claims;
using System.Text;
using Logistics.Core.Data;
using Logistics.Core.Domain;
using Logistics.Web.Access;
using Microsoft.EntityFrameworkCore;

namespace Logistics.Web.Api;

public sealed record SiteDto(Guid Id, Guid OrganizationId, string OrganizationCode, string Code, string Name,
    string TimeZoneId, bool IsActive, long Version);
public sealed record SiteCreate(Guid OrganizationId, string? Code, string? Name, string? TimeZoneId);
public sealed record SiteChange(long? ExpectedVersion, string? Name, string? TimeZoneId);

public sealed record VehicleDto(Guid Id, Guid SiteId, string SiteCode, string Code, string Description,
    string CapacityUnit, decimal CapacityQuantity, bool IsActive, long Version);
public sealed record VehicleCreate(Guid SiteId, string? Code, string? Description, decimal? CapacityQuantity);
public sealed record VehicleChange(long? ExpectedVersion, string? Description, decimal? CapacityQuantity);

public sealed record DriverDto(Guid Id, Guid SiteId, string SiteCode, string Code, string FullName,
    bool IsActive, long Version);
public sealed record DriverCreate(Guid SiteId, string? Code, string? FullName);
public sealed record DriverChange(long? ExpectedVersion, string? FullName);

public static class MasterDataEndpoints
{
    public static void MapMasterData(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization();

        // Sites
        api.MapGet("/sites", ListSites);
        api.MapGet("/sites/{id:guid}", GetSite);
        api.MapPost("/sites", PostSite);
        api.MapPatch("/sites/{id:guid}", PatchSite);
        api.MapPost("/sites/{id:guid}/deactivate", DeactivateSite);
        api.MapPost("/sites/{id:guid}/activate", ActivateSite);

        // Vehicles
        api.MapGet("/vehicles", ListVehicles);
        api.MapGet("/vehicles/export", ExportVehicles);
        api.MapGet("/vehicles/{id:guid}", GetVehicle);
        api.MapPost("/vehicles", PostVehicle);
        api.MapPatch("/vehicles/{id:guid}", PatchVehicle);
        api.MapPost("/vehicles/{id:guid}/deactivate", DeactivateVehicle);
        api.MapPost("/vehicles/{id:guid}/activate", ActivateVehicle);

        // Drivers
        api.MapGet("/drivers", ListDrivers);
        api.MapGet("/drivers/export", ExportDrivers);
        api.MapGet("/drivers/{id:guid}", GetDriver);
        api.MapPost("/drivers", PostDriver);
        api.MapPatch("/drivers/{id:guid}", PatchDriver);
        api.MapPost("/drivers/{id:guid}/deactivate", DeactivateDriver);
        api.MapPost("/drivers/{id:guid}/activate", ActivateDriver);
    }

    // ------------------------------------------------------------------ helpers

    private static bool ValidZone(string zone)
    {
        try { TimeZoneInfo.FindSystemTimeZoneById(zone); return true; }
        catch (Exception) { return false; }
    }

    private static IResult? CheckStatusBody(StatusChange body, Errors errors)
    {
        if (body.ExpectedVersion is null) errors.Add("expectedVersion", "Required.");
        var reason = body.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500) errors.Add("reason", "Required, up to 500 characters.");
        return errors.Any ? errors.Result() : null;
    }

    // ------------------------------------------------------------------ sites

    private static IQueryable<SiteDto> SiteQuery(LogisticsDbContext db, List<Guid> siteIds) =>
        from s in db.Sites.AsNoTracking()
        where siteIds.Contains(s.Id)
        join o in db.Organizations on s.OrganizationId equals o.Id
        orderby o.Code, s.Code
        select new SiteDto(s.Id, s.OrganizationId, o.Code, s.Code, s.Name, s.TimeZoneId, s.IsActive, s.Version);

    private static async Task<IResult> ListSites(ClaimsPrincipal user, AccessResolver resolver, LogisticsDbContext db,
        CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        var items = await SiteQuery(db, access.SiteIdsFor(Policy.EveryRole)).ToListAsync(ct);
        return Results.Ok(new { total = items.Count, items });
    }

    private static async Task<IResult> GetSite(Guid id, ClaimsPrincipal user, AccessResolver resolver,
        LogisticsDbContext db, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (site is null) return Problems.NotFound();
        var denied = access.Gate(site.OrganizationId, site.Id, Policy.EveryRole);
        if (denied is not null) return denied;

        var dto = await SiteQuery(db, new List<Guid> { id }).FirstAsync(ct);
        var hours = await db.OperatingCalendars.AsNoTracking()
            .Where(c => c.SiteId == id).OrderBy(c => c.DayOfWeek).ToListAsync(ct);
        return Results.Ok(new
        {
            site = dto,
            operatingHours = hours.Select(c => new
            {
                day = c.DayOfWeek.ToString(),
                opensAt = c.OpensAt.ToString("HH:mm", CultureInfo.InvariantCulture),
                closesAt = c.ClosesAt.ToString("HH:mm", CultureInfo.InvariantCulture)
            })
        });
    }

    private static async Task<IResult> PostSite(SiteCreate body, ClaimsPrincipal user, AccessResolver resolver,
        LogisticsDbContext db, HttpContext http, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        // Creating a site needs an organization-wide administrator grant for that organization.
        var grant = access.Grants.FirstOrDefault(g => g.OrganizationId == body.OrganizationId);
        if (grant is null) return Problems.NotFound();
        if (grant.Role != Roles.OrganizationAdministrator || !grant.AllSites) return Problems.Forbidden();

        var errors = new Errors();
        var code = errors.Code("code", body.Code);
        var name = errors.Text("name", body.Name, 200);
        var zone = body.TimeZoneId?.Trim();
        if (string.IsNullOrEmpty(zone) || zone.Length > 64 || !ValidZone(zone))
            errors.Add("timeZoneId", "Required. Must be a valid time zone id, for example Asia/Kolkata.");
        if (errors.Any) return errors.Result();

        if (await db.Sites.AnyAsync(s => s.OrganizationId == body.OrganizationId && s.Code == code, ct))
            return Problems.Conflict($"Site code '{code}' already exists in this organization.");

        var site = new Site
        {
            Id = Guid.NewGuid(), OrganizationId = body.OrganizationId, Code = code!, Name = name!, TimeZoneId = zone!
        };
        db.Sites.Add(site);
        AuditWriter.Add(db, access, http, "site.create", "Site", site.Id, site.Version, site.OrganizationId, site.Id);
        var failed = await Saving.TrySaveAsync(db, ct);
        if (failed is not null) return failed;

        return Results.Created($"/api/v1/sites/{site.Id}",
            await SiteQuery(db, new List<Guid> { site.Id }).FirstAsync(ct));
    }

    private static async Task<IResult> PatchSite(Guid id, SiteChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (site is null) return Problems.NotFound();
        var denied = access.Gate(site.OrganizationId, site.Id, Policy.AdminOnly);
        if (denied is not null) return denied;

        var errors = new Errors();
        if (body.ExpectedVersion is null) errors.Add("expectedVersion", "Required.");
        if (body.Name is null && body.TimeZoneId is null) errors.Add("body", "Give at least one field to change.");
        string? name = null, zone = null;
        if (body.Name is not null) name = errors.Text("name", body.Name, 200);
        if (body.TimeZoneId is not null)
        {
            zone = body.TimeZoneId.Trim();
            if (zone.Length == 0 || zone.Length > 64 || !ValidZone(zone)) errors.Add("timeZoneId", "Must be a valid time zone id.");
        }
        if (errors.Any) return errors.Result();

        if (body.ExpectedVersion != site.Version)
            return Problems.Conflict($"Stale version. Current version is {site.Version}.");

        if (name is not null) site.Name = name;
        if (zone is not null) site.TimeZoneId = zone;
        site.Version++;
        AuditWriter.Add(db, access, http, "site.update", "Site", site.Id, site.Version, site.OrganizationId, site.Id);
        var failed = await Saving.TrySaveAsync(db, ct);
        if (failed is not null) return failed;
        return Results.Ok(await SiteQuery(db, new List<Guid> { id }).FirstAsync(ct));
    }

    private static Task<IResult> DeactivateSite(Guid id, StatusChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct) =>
        SetSiteActive(id, false, body, user, resolver, db, http, ct);

    private static Task<IResult> ActivateSite(Guid id, StatusChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct) =>
        SetSiteActive(id, true, body, user, resolver, db, http, ct);

    private static async Task<IResult> SetSiteActive(Guid id, bool active, StatusChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (site is null) return Problems.NotFound();
        var denied = access.Gate(site.OrganizationId, site.Id, Policy.AdminOnly);
        if (denied is not null) return denied;

        var invalid = CheckStatusBody(body, new Errors());
        if (invalid is not null) return invalid;
        if (body.ExpectedVersion != site.Version)
            return Problems.Conflict($"Stale version. Current version is {site.Version}.");
        if (site.IsActive == active)
            return Problems.Conflict(active ? "Site is already active." : "Site is already inactive.");
        if (!active && (await db.Vehicles.AnyAsync(v => v.SiteId == id && v.IsActive, ct)
                        || await db.Drivers.AnyAsync(d => d.SiteId == id && d.IsActive, ct)))
            return Problems.Conflict("Deactivate the site's active vehicles and drivers first.");

        site.IsActive = active;
        site.Version++;
        AuditWriter.Add(db, access, http, active ? "site.activate" : "site.deactivate", "Site", site.Id, site.Version,
            site.OrganizationId, site.Id, body.Reason!.Trim());
        var failed = await Saving.TrySaveAsync(db, ct);
        if (failed is not null) return failed;
        return Results.Ok(await SiteQuery(db, new List<Guid> { id }).FirstAsync(ct));
    }

    // ------------------------------------------------------------------ vehicles

    private static IQueryable<VehicleDto> VehicleQuery(LogisticsDbContext db, List<Guid> siteIds, Guid? siteId, bool? active, Guid? id = null)
    {
        // The scope is part of the query itself: rows outside the caller's sites are never read.
        var q = db.Vehicles.AsNoTracking().Where(v => siteIds.Contains(v.SiteId));
        if (siteId is Guid sid) q = q.Where(v => v.SiteId == sid);
        if (active is bool a) q = q.Where(v => v.IsActive == a);
        if (id is Guid vid) q = q.Where(v => v.Id == vid);   // filter BEFORE projecting to the DTO
        return from v in q
               join s in db.Sites on v.SiteId equals s.Id
               orderby s.Code, v.Code
               select new VehicleDto(v.Id, v.SiteId, s.Code, v.Code, v.Description, v.CapacityUnit,
                   v.CapacityQuantity, v.IsActive, v.Version);
    }

    private static async Task<IResult> ListVehicles(ClaimsPrincipal user, AccessResolver resolver,
        LogisticsDbContext db, int? page, int? pageSize, Guid? siteId, bool? active, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        var siteIds = access.SiteIdsFor(Policy.ReadRoles);
        if (siteIds.Count == 0) return Problems.Forbidden();

        var (p, size) = Paging.Normalize(page, pageSize);
        var q = VehicleQuery(db, siteIds, siteId, active);
        var total = await q.CountAsync(ct);          // the count uses the SAME scoped query
        var items = await q.Skip((p - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(new { total, page = p, pageSize = size, items });
    }

    private static async Task<IResult> ExportVehicles(ClaimsPrincipal user, AccessResolver resolver,
        LogisticsDbContext db, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        var siteIds = access.SiteIdsFor(Policy.ReadRoles);
        if (siteIds.Count == 0) return Problems.Forbidden();

        var rows = await VehicleQuery(db, siteIds, null, null).ToListAsync(ct);   // same scoped query
        var sb = new StringBuilder("Code,Site,Description,CapacityUnit,CapacityQuantity,Active,Version\n");
        foreach (var r in rows)
            sb.Append(string.Join(',', Csv.Cell(r.Code), Csv.Cell(r.SiteCode), Csv.Cell(r.Description),
                Csv.Cell(r.CapacityUnit), r.CapacityQuantity.ToString(CultureInfo.InvariantCulture),
                r.IsActive ? "true" : "false", r.Version.ToString(CultureInfo.InvariantCulture))).Append('\n');
        return Results.Text(sb.ToString(), "text/csv");
    }

    private static async Task<IResult> GetVehicle(Guid id, ClaimsPrincipal user, AccessResolver resolver,
        LogisticsDbContext db, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var v = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return Problems.NotFound();
        var denied = access.Gate(v.OrganizationId, v.SiteId, Policy.ReadRoles);
        if (denied is not null) return denied;

        return Results.Ok(await VehicleQuery(db, new List<Guid> { v.SiteId }, null, null, id).FirstAsync(ct));
    }

    private static async Task<IResult> PostVehicle(VehicleCreate body, ClaimsPrincipal user, AccessResolver resolver,
        LogisticsDbContext db, HttpContext http, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == body.SiteId, ct);
        if (site is null) return Problems.NotFound();
        var denied = access.Gate(site.OrganizationId, site.Id, Policy.WriteRoles);
        if (denied is not null) return denied;

        var errors = new Errors();
        var code = errors.Code("code", body.Code);
        var description = errors.Text("description", body.Description, 300);
        if (body.CapacityQuantity is not > 0 or > 100000) errors.Add("capacityQuantity", "Required. Greater than 0, at most 100000.");
        if (errors.Any) return errors.Result();

        if (!site.IsActive) return Problems.Conflict("The site is inactive.");
        if (await db.Vehicles.AnyAsync(v => v.OrganizationId == site.OrganizationId && v.Code == code, ct))
            return Problems.Conflict($"Vehicle code '{code}' already exists in this organization.");

        var vehicle = new Vehicle
        {
            Id = Guid.NewGuid(), OrganizationId = site.OrganizationId, SiteId = site.Id, Code = code!,
            Description = description!, CapacityUnit = "CASE", CapacityQuantity = body.CapacityQuantity!.Value
        };
        db.Vehicles.Add(vehicle);
        AuditWriter.Add(db, access, http, "vehicle.create", "Vehicle", vehicle.Id, vehicle.Version,
            vehicle.OrganizationId, vehicle.SiteId);
        var failed = await Saving.TrySaveAsync(db, ct);
        if (failed is not null) return failed;

        var dto = await VehicleQuery(db, new List<Guid> { site.Id }, null, null, vehicle.Id).FirstAsync(ct);
        return Results.Created($"/api/v1/vehicles/{vehicle.Id}", dto);
    }

    private static async Task<IResult> PatchVehicle(Guid id, VehicleChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var v = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return Problems.NotFound();
        var denied = access.Gate(v.OrganizationId, v.SiteId, Policy.WriteRoles);
        if (denied is not null) return denied;

        var errors = new Errors();
        if (body.ExpectedVersion is null) errors.Add("expectedVersion", "Required.");
        if (body.Description is null && body.CapacityQuantity is null) errors.Add("body", "Give at least one field to change.");
        string? description = null;
        if (body.Description is not null) description = errors.Text("description", body.Description, 300);
        if (body.CapacityQuantity is not null && (body.CapacityQuantity <= 0 || body.CapacityQuantity > 100000))
            errors.Add("capacityQuantity", "Greater than 0, at most 100000.");
        if (errors.Any) return errors.Result();

        if (body.ExpectedVersion != v.Version)
            return Problems.Conflict($"Stale version. Current version is {v.Version}.");

        if (description is not null) v.Description = description;
        if (body.CapacityQuantity is not null) v.CapacityQuantity = body.CapacityQuantity.Value;
        v.Version++;
        v.UpdatedAt = DateTimeOffset.UtcNow;
        AuditWriter.Add(db, access, http, "vehicle.update", "Vehicle", v.Id, v.Version, v.OrganizationId, v.SiteId);
        var failed = await Saving.TrySaveAsync(db, ct);
        if (failed is not null) return failed;
        return Results.Ok(await VehicleQuery(db, new List<Guid> { v.SiteId }, null, null, id).FirstAsync(ct));
    }

    private static Task<IResult> DeactivateVehicle(Guid id, StatusChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct) =>
        SetVehicleActive(id, false, body, user, resolver, db, http, ct);

    private static Task<IResult> ActivateVehicle(Guid id, StatusChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct) =>
        SetVehicleActive(id, true, body, user, resolver, db, http, ct);

    private static async Task<IResult> SetVehicleActive(Guid id, bool active, StatusChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var v = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return Problems.NotFound();
        var denied = access.Gate(v.OrganizationId, v.SiteId, Policy.WriteRoles);
        if (denied is not null) return denied;

        var invalid = CheckStatusBody(body, new Errors());
        if (invalid is not null) return invalid;
        if (body.ExpectedVersion != v.Version)
            return Problems.Conflict($"Stale version. Current version is {v.Version}.");
        if (v.IsActive == active)
            return Problems.Conflict(active ? "Vehicle is already active." : "Vehicle is already inactive.");

        v.IsActive = active;
        v.Version++;
        v.UpdatedAt = DateTimeOffset.UtcNow;
        AuditWriter.Add(db, access, http, active ? "vehicle.activate" : "vehicle.deactivate", "Vehicle", v.Id,
            v.Version, v.OrganizationId, v.SiteId, body.Reason!.Trim());
        var failed = await Saving.TrySaveAsync(db, ct);
        if (failed is not null) return failed;
        return Results.Ok(await VehicleQuery(db, new List<Guid> { v.SiteId }, null, null, id).FirstAsync(ct));
    }

    // ------------------------------------------------------------------ drivers

    private static IQueryable<DriverDto> DriverQuery(LogisticsDbContext db, List<Guid> readSiteIds,
        List<Guid> ownSiteIds, Guid userId, Guid? siteId, bool? active, Guid? id = null)
    {
        // Auditors/planners/admins see drivers of their sites.
        // A restricted driver sees ONLY the driver record linked to their own sign-in.
        var q = db.Drivers.AsNoTracking().Where(d =>
            readSiteIds.Contains(d.SiteId) ||
            (ownSiteIds.Contains(d.SiteId) && d.UserAccountId == userId));
        if (siteId is Guid sid) q = q.Where(d => d.SiteId == sid);
        if (active is bool a) q = q.Where(d => d.IsActive == a);
        if (id is Guid did) q = q.Where(d => d.Id == did);   // filter BEFORE projecting to the DTO
        return from d in q
               join s in db.Sites on d.SiteId equals s.Id
               orderby s.Code, d.Code
               select new DriverDto(d.Id, d.SiteId, s.Code, d.Code, d.FullName, d.IsActive, d.Version);
    }

    private static async Task<IResult> ListDrivers(ClaimsPrincipal user, AccessResolver resolver,
        LogisticsDbContext db, int? page, int? pageSize, Guid? siteId, bool? active, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        var readSites = access.SiteIdsFor(Policy.ReadRoles);
        var ownSites = access.SiteIdsFor(new[] { Roles.RestrictedDriver });
        if (readSites.Count == 0 && ownSites.Count == 0) return Problems.Forbidden();

        var (p, size) = Paging.Normalize(page, pageSize);
        var q = DriverQuery(db, readSites, ownSites, access.UserId, siteId, active);
        var total = await q.CountAsync(ct);
        var items = await q.Skip((p - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(new { total, page = p, pageSize = size, items });
    }

    private static async Task<IResult> ExportDrivers(ClaimsPrincipal user, AccessResolver resolver,
        LogisticsDbContext db, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;
        var readSites = access.SiteIdsFor(Policy.ReadRoles);
        if (readSites.Count == 0) return Problems.Forbidden();   // restricted drivers cannot export

        var rows = await DriverQuery(db, readSites, new List<Guid>(), access.UserId, null, null).ToListAsync(ct);
        var sb = new StringBuilder("Code,Site,FullName,Active,Version\n");
        foreach (var r in rows)
            sb.Append(string.Join(',', Csv.Cell(r.Code), Csv.Cell(r.SiteCode), Csv.Cell(r.FullName),
                r.IsActive ? "true" : "false", r.Version.ToString(CultureInfo.InvariantCulture))).Append('\n');
        return Results.Text(sb.ToString(), "text/csv");
    }

    private static async Task<IResult> GetDriver(Guid id, ClaimsPrincipal user, AccessResolver resolver,
        LogisticsDbContext db, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var d = await db.Drivers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Problems.NotFound();
        var grant = access.GrantFor(d.OrganizationId, d.SiteId);
        if (grant is null) return Problems.NotFound();

        var allowed = Policy.ReadRoles.Contains(grant.Role)
                      || (grant.Role == Roles.RestrictedDriver && d.UserAccountId == access.UserId);
        if (!allowed)
            // A restricted driver asking for someone else's record gets 404: it stays hidden.
            return grant.Role == Roles.RestrictedDriver ? Problems.NotFound() : Problems.Forbidden();

        var siteIds = new List<Guid> { d.SiteId };
        return Results.Ok(await DriverQuery(db, siteIds, siteIds, access.UserId, null, null, id).FirstAsync(ct));
    }

    private static async Task<IResult> PostDriver(DriverCreate body, ClaimsPrincipal user, AccessResolver resolver,
        LogisticsDbContext db, HttpContext http, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == body.SiteId, ct);
        if (site is null) return Problems.NotFound();
        var denied = access.Gate(site.OrganizationId, site.Id, Policy.WriteRoles);
        if (denied is not null) return denied;

        var errors = new Errors();
        var code = errors.Code("code", body.Code);
        var fullName = errors.Text("fullName", body.FullName, 200);
        if (errors.Any) return errors.Result();

        if (!site.IsActive) return Problems.Conflict("The site is inactive.");
        if (await db.Drivers.AnyAsync(d => d.OrganizationId == site.OrganizationId && d.Code == code, ct))
            return Problems.Conflict($"Driver code '{code}' already exists in this organization.");

        var driver = new Driver
        {
            Id = Guid.NewGuid(), OrganizationId = site.OrganizationId, SiteId = site.Id, Code = code!, FullName = fullName!
        };
        db.Drivers.Add(driver);
        AuditWriter.Add(db, access, http, "driver.create", "Driver", driver.Id, driver.Version,
            driver.OrganizationId, driver.SiteId);
        var failed = await Saving.TrySaveAsync(db, ct);
        if (failed is not null) return failed;

        var ids = new List<Guid> { site.Id };
        var dto = await DriverQuery(db, ids, ids, access.UserId, null, null, driver.Id).FirstAsync(ct);
        return Results.Created($"/api/v1/drivers/{driver.Id}", dto);
    }

    private static async Task<IResult> PatchDriver(Guid id, DriverChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var d = await db.Drivers.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Problems.NotFound();
        var denied = access.Gate(d.OrganizationId, d.SiteId, Policy.WriteRoles);
        if (denied is not null) return denied;

        var errors = new Errors();
        if (body.ExpectedVersion is null) errors.Add("expectedVersion", "Required.");
        var fullName = errors.Text("fullName", body.FullName, 200);
        if (errors.Any) return errors.Result();

        if (body.ExpectedVersion != d.Version)
            return Problems.Conflict($"Stale version. Current version is {d.Version}.");

        d.FullName = fullName!;
        d.Version++;
        d.UpdatedAt = DateTimeOffset.UtcNow;
        AuditWriter.Add(db, access, http, "driver.update", "Driver", d.Id, d.Version, d.OrganizationId, d.SiteId);
        var failed = await Saving.TrySaveAsync(db, ct);
        if (failed is not null) return failed;

        var ids = new List<Guid> { d.SiteId };
        return Results.Ok(await DriverQuery(db, ids, ids, access.UserId, null, null, id).FirstAsync(ct));
    }

    private static Task<IResult> DeactivateDriver(Guid id, StatusChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct) =>
        SetDriverActive(id, false, body, user, resolver, db, http, ct);

    private static Task<IResult> ActivateDriver(Guid id, StatusChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct) =>
        SetDriverActive(id, true, body, user, resolver, db, http, ct);

    private static async Task<IResult> SetDriverActive(Guid id, bool active, StatusChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var d = await db.Drivers.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Problems.NotFound();
        var denied = access.Gate(d.OrganizationId, d.SiteId, Policy.WriteRoles);
        if (denied is not null) return denied;

        var invalid = CheckStatusBody(body, new Errors());
        if (invalid is not null) return invalid;
        if (body.ExpectedVersion != d.Version)
            return Problems.Conflict($"Stale version. Current version is {d.Version}.");
        if (d.IsActive == active)
            return Problems.Conflict(active ? "Driver is already active." : "Driver is already inactive.");

        d.IsActive = active;
        d.Version++;
        d.UpdatedAt = DateTimeOffset.UtcNow;
        AuditWriter.Add(db, access, http, active ? "driver.activate" : "driver.deactivate", "Driver", d.Id,
            d.Version, d.OrganizationId, d.SiteId, body.Reason!.Trim());
        var failed = await Saving.TrySaveAsync(db, ct);
        if (failed is not null) return failed;

        var ids = new List<Guid> { d.SiteId };
        return Results.Ok(await DriverQuery(db, ids, ids, access.UserId, null, null, id).FirstAsync(ct));
    }
}
