using System.Security.Claims;
using Logistics.Core.Data;
using Logistics.Core.Domain;
using Logistics.Web.Access;
using Microsoft.EntityFrameworkCore;

namespace Logistics.Web.Api;

public sealed record MembershipDto(Guid Id, string UserName, string Organization, string Role, bool AllSites,
    IReadOnlyList<string> Sites, DateTimeOffset? RevokedAt, long Version);
public sealed record MembershipCreate(string? UserName, Guid OrganizationId, string? Role, bool AllSites, List<Guid>? SiteIds);
public sealed record AuditDto(long Id, DateTimeOffset OccurredAt, string ActorUserName, string Action, string EntityType,
    Guid EntityId, long EntityVersion, Guid? OrganizationId, Guid? SiteId, string? Reason, string CorrelationId);

public static class AdministrationEndpoints
{
    public static void MapAdministration(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization();
        api.MapGet("/memberships", ListMemberships);
        api.MapPost("/memberships", PostMembership);
        api.MapPost("/memberships/{id:guid}/revoke", RevokeMembership);
        api.MapGet("/audit-events", ListAuditEvents);   // read only: there is no way to change or delete audit events
    }

    private static async Task<IResult> ListMemberships(ClaimsPrincipal user, AccessResolver resolver,
        LogisticsDbContext db, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var orgIds = access.Grants.Where(g => g.Role == Roles.OrganizationAdministrator && g.AllSites)
            .Select(g => g.OrganizationId).ToList();
        if (orgIds.Count == 0) return Problems.Forbidden();

        var rows = await db.Memberships.AsNoTracking().Include(m => m.Sites)
            .Where(m => orgIds.Contains(m.OrganizationId)).OrderBy(m => m.CreatedAt).Take(200).ToListAsync(ct);
        var userIds = rows.Select(m => m.UserAccountId).Distinct().ToList();
        var users = await db.UserAccounts.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.UserName, ct);
        var orgs = await db.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, o => o.Code, ct);
        var sites = await db.Sites.AsNoTracking().Where(s => orgIds.Contains(s.OrganizationId))
            .ToDictionaryAsync(s => s.Id, s => s.Code, ct);

        var items = rows.Select(m => new MembershipDto(m.Id, users[m.UserAccountId], orgs[m.OrganizationId], m.Role,
            m.AllSites, m.Sites.Select(s => sites[s.SiteId]).OrderBy(c => c).ToList(), m.RevokedAt, m.Version)).ToList();
        return Results.Ok(new { total = items.Count, items });
    }

    private static async Task<IResult> PostMembership(MembershipCreate body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var grant = access.Grants.FirstOrDefault(g => g.OrganizationId == body.OrganizationId);
        if (grant is null) return Problems.NotFound();
        if (grant.Role != Roles.OrganizationAdministrator || !grant.AllSites) return Problems.Forbidden();

        var errors = new Errors();
        var role = body.Role?.Trim();
        if (string.IsNullOrEmpty(role) || !Roles.IsKnown(role)) errors.Add("role", "Must be one of the four known roles.");
        var userName = body.UserName?.Trim();
        var target = string.IsNullOrEmpty(userName) ? null
            : await db.UserAccounts.AsNoTracking().FirstOrDefaultAsync(u => u.UserName == userName, ct);
        if (target is null) errors.Add("userName", "Unknown user.");

        var siteIds = (body.SiteIds ?? new List<Guid>()).Distinct().ToList();
        if (body.AllSites && siteIds.Count > 0) errors.Add("siteIds", "Leave empty when allSites is true.");
        if (!body.AllSites)
        {
            if (siteIds.Count == 0) errors.Add("siteIds", "Give at least one site when allSites is false.");
            else
            {
                var found = await db.Sites.AsNoTracking()
                    .CountAsync(s => s.OrganizationId == body.OrganizationId && siteIds.Contains(s.Id), ct);
                if (found != siteIds.Count) errors.Add("siteIds", "Every site must belong to this organization.");
            }
        }
        if (errors.Any) return errors.Result();

        if (await db.Memberships.AnyAsync(m => m.UserAccountId == target!.Id
                                               && m.OrganizationId == body.OrganizationId && m.RevokedAt == null, ct))
            return Problems.Conflict("This user already has an active membership in the organization.");

        var membership = new Membership
        {
            Id = Guid.NewGuid(), UserAccountId = target!.Id, OrganizationId = body.OrganizationId, Role = role!,
            AllSites = body.AllSites,
            Sites = siteIds.Select(s => new MembershipSite { SiteId = s, OrganizationId = body.OrganizationId }).ToList()
        };
        db.Memberships.Add(membership);
        AuditWriter.Add(db, access, http, "membership.create", "Membership", membership.Id, membership.Version,
            membership.OrganizationId, null);
        var failed = await Saving.TrySaveAsync(db, ct);
        if (failed is not null) return failed;

        return Results.Created($"/api/v1/memberships/{membership.Id}",
            new { id = membership.Id, userName = target.UserName, role = membership.Role, version = membership.Version });
    }

    private static async Task<IResult> RevokeMembership(Guid id, StatusChange body, ClaimsPrincipal user,
        AccessResolver resolver, LogisticsDbContext db, HttpContext http, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var m = await db.Memberships.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return Problems.NotFound();
        var grant = access.Grants.FirstOrDefault(g => g.OrganizationId == m.OrganizationId);
        if (grant is null) return Problems.NotFound();
        if (grant.Role != Roles.OrganizationAdministrator || !grant.AllSites) return Problems.Forbidden();

        var errors = new Errors();
        if (body.ExpectedVersion is null) errors.Add("expectedVersion", "Required.");
        var reason = body.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500) errors.Add("reason", "Required, up to 500 characters.");
        if (errors.Any) return errors.Result();

        if (body.ExpectedVersion != m.Version) return Problems.Conflict($"Stale version. Current version is {m.Version}.");
        if (m.RevokedAt is not null) return Problems.Conflict("Membership is already revoked.");
        if (m.UserAccountId == access.UserId) return Problems.Conflict("You cannot revoke your own membership.");

        m.RevokedAt = DateTimeOffset.UtcNow;   // takes effect on the very next request of that user
        m.Version++;
        AuditWriter.Add(db, access, http, "membership.revoke", "Membership", m.Id, m.Version, m.OrganizationId, null, reason);
        var failed = await Saving.TrySaveAsync(db, ct);
        if (failed is not null) return failed;
        return Results.Ok(new { id = m.Id, revokedAt = m.RevokedAt, version = m.Version });
    }

    private static async Task<IResult> ListAuditEvents(ClaimsPrincipal user, AccessResolver resolver,
        LogisticsDbContext db, int? page, int? pageSize, string? entityType, Guid? entityId, CancellationToken ct)
    {
        var (access, fail) = await Caller.GetAsync(user, resolver, ct);
        if (access is null) return fail!;

        var auditGrants = access.Grants.Where(g => Policy.AuditRoles.Contains(g.Role)).ToList();
        var wholeOrgs = auditGrants.Where(g => g.AllSites).Select(g => g.OrganizationId).ToList();
        var limitedSites = auditGrants.Where(g => !g.AllSites).SelectMany(g => g.SiteIds).Distinct().ToList();
        if (wholeOrgs.Count == 0 && limitedSites.Count == 0) return Problems.Forbidden();

        var q = db.AuditEvents.AsNoTracking().Where(e =>
            (e.OrganizationId.HasValue && wholeOrgs.Contains(e.OrganizationId.Value)) ||
            (e.SiteId.HasValue && limitedSites.Contains(e.SiteId.Value)));
        if (!string.IsNullOrWhiteSpace(entityType)) q = q.Where(e => e.EntityType == entityType);
        if (entityId is Guid eid) q = q.Where(e => e.EntityId == eid);

        var (p, size) = Paging.Normalize(page, pageSize);
        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(e => e.Id).Skip((p - 1) * size).Take(size)
            .Select(e => new AuditDto(e.Id, e.OccurredAt, e.ActorUserName, e.Action, e.EntityType, e.EntityId,
                e.EntityVersion, e.OrganizationId, e.SiteId, e.Reason, e.CorrelationId))
            .ToListAsync(ct);
        return Results.Ok(new { total, page = p, pageSize = size, items });
    }
}
