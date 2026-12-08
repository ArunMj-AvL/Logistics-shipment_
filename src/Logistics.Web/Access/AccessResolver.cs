using System.Security.Claims;
using Logistics.Core.Data;
using Logistics.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Logistics.Web.Access;

/// <summary>One active grant: a role in one organization, for some sites.</summary>
public sealed record Grant(
    Guid MembershipId,
    Guid OrganizationId,
    string OrganizationCode,
    string Role,
    bool AllSites,
    IReadOnlyList<Guid> SiteIds,
    IReadOnlyList<string> SiteCodes);

public sealed record AccessContext(Guid UserId, string UserName, IReadOnlyList<Grant> Grants)
{
    /// <summary>True when any active grant covers this site of this organization.</summary>
    public bool CanSeeSite(Guid organizationId, Guid siteId) =>
        Grants.Any(g => g.OrganizationId == organizationId && g.SiteIds.Contains(siteId));

    public bool HasRole(Guid organizationId, params string[] roles) =>
        Grants.Any(g => g.OrganizationId == organizationId && roles.Contains(g.Role));
}

/// <summary>
/// Works out what the signed-in user may do. The token only says WHO the user is.
/// What the user may do is read from the Membership table on every request,
/// so a revoked membership stops working on the very next request.
/// </summary>
public sealed class AccessResolver(LogisticsDbContext db)
{
    public async Task<AccessContext?> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        var sub = principal.FindFirst("sub")?.Value;
        if (!Guid.TryParse(sub, out var userId)) return null;

        var user = await db.UserAccounts.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId && u.IsEnabled, ct);
        if (user is null) return null;

        var memberships = await db.Memberships.AsNoTracking()
            .Include(m => m.Sites)
            .Where(m => m.UserAccountId == userId && m.RevokedAt == null)
            .ToListAsync(ct);

        var orgIds = memberships.Select(m => m.OrganizationId).Distinct().ToList();
        var orgs = await db.Organizations.AsNoTracking()
            .Where(o => orgIds.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, ct);
        var sites = await db.Sites.AsNoTracking()
            .Where(s => orgIds.Contains(s.OrganizationId))
            .ToListAsync(ct);

        var grants = new List<Grant>();
        foreach (var m in memberships)
        {
            if (!Roles.IsKnown(m.Role)) continue;

            var allowed = m.AllSites
                ? sites.Where(s => s.OrganizationId == m.OrganizationId).ToList()
                : sites.Where(s => s.OrganizationId == m.OrganizationId
                                   && m.Sites.Any(ms => ms.SiteId == s.Id)).ToList();

            grants.Add(new Grant(
                m.Id,
                m.OrganizationId,
                orgs[m.OrganizationId].Code,
                m.Role,
                m.AllSites,
                allowed.Select(s => s.Id).ToList(),
                allowed.Select(s => s.Code).OrderBy(c => c).ToList()));
        }

        return new AccessContext(user.Id, user.UserName, grants);
    }
}
