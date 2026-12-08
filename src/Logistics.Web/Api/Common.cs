using System.Security.Claims;
using System.Text.RegularExpressions;
using Logistics.Core.Data;
using Logistics.Core.Domain;
using Logistics.Web.Access;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Logistics.Web.Api;

/// <summary>
/// Who may do what. These four roles are SYNTHETIC and PROVISIONAL (TL-OQ-01 is still open).
/// Changing a rule here changes it everywhere.
/// </summary>
internal static class Policy
{
    public static readonly string[] ReadRoles =
        { Roles.OrganizationAdministrator, Roles.PlannerDispatcher, Roles.ReadOnlyAuditor };

    public static readonly string[] WriteRoles =
        { Roles.OrganizationAdministrator, Roles.PlannerDispatcher };

    public static readonly string[] AdminOnly = { Roles.OrganizationAdministrator };

    public static readonly string[] AuditRoles =
        { Roles.OrganizationAdministrator, Roles.ReadOnlyAuditor };

    public static readonly string[] EveryRole =
    {
        Roles.OrganizationAdministrator, Roles.PlannerDispatcher,
        Roles.RestrictedDriver, Roles.ReadOnlyAuditor
    };
}

/// <summary>The four answer shapes. Out-of-scope and not-existing give the SAME 404, so nothing leaks.</summary>
internal static class Problems
{
    public static IResult Unauthorized() => Results.Problem(statusCode: 401, title: "Unauthorized");
    public static IResult Forbidden() => Results.Problem(statusCode: 403, title: "Forbidden",
        detail: "Your role does not allow this action.");
    public static IResult NotFound() => Results.Problem(statusCode: 404, title: "Not found");
    public static IResult Conflict(string detail) => Results.Problem(statusCode: 409, title: "Conflict", detail: detail);
}

internal static class Caller
{
    /// <summary>Reads the caller's current grants from the database. 401 if unknown, 403 if no active grant.</summary>
    public static async Task<(AccessContext? Access, IResult? Failure)> GetAsync(
        ClaimsPrincipal user, AccessResolver resolver, CancellationToken ct)
    {
        var access = await resolver.ResolveAsync(user, ct);
        if (access is null) return (null, Problems.Unauthorized());
        if (access.Grants.Count == 0) return (null, Problems.Forbidden());
        return (access, null);
    }
}

internal static class AccessExtensions
{
    public static Grant? GrantFor(this AccessContext a, Guid organizationId, Guid siteId) =>
        a.Grants.FirstOrDefault(g => g.OrganizationId == organizationId && g.SiteIds.Contains(siteId));

    /// <summary>Ids of every site where the caller holds one of these roles.</summary>
    public static List<Guid> SiteIdsFor(this AccessContext a, string[] roles) =>
        a.Grants.Where(g => roles.Contains(g.Role)).SelectMany(g => g.SiteIds).Distinct().ToList();

    /// <summary>
    /// The rule for one record: no grant covering its site = 404 (hidden).
    /// A grant with a role that is not allowed = 403. Otherwise null (allowed).
    /// </summary>
    public static IResult? Gate(this AccessContext a, Guid organizationId, Guid siteId, string[] roles)
    {
        var grant = a.GrantFor(organizationId, siteId);
        if (grant is null) return Problems.NotFound();
        if (!roles.Contains(grant.Role)) return Problems.Forbidden();
        return null;
    }
}

internal static class AuditWriter
{
    /// <summary>
    /// Adds an audit event to the SAME DbContext as the change. One SaveChanges writes both
    /// in one transaction, so a change never exists without its audit record (and the reverse).
    /// </summary>
    public static void Add(LogisticsDbContext db, AccessContext actor, HttpContext http, string action,
        string entityType, Guid entityId, long version, Guid? organizationId, Guid? siteId, string? reason = null)
    {
        db.AuditEvents.Add(new AuditEvent
        {
            OccurredAt = DateTimeOffset.UtcNow,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            EntityVersion = version,
            OrganizationId = organizationId,
            SiteId = siteId,
            Reason = reason,
            CorrelationId = http.TraceIdentifier
        });
    }
}

internal static class Saving
{
    /// <summary>Saves everything at once. Returns a 409 answer instead of throwing for stale or duplicate data.</summary>
    public static async Task<IResult?> TrySaveAsync(LogisticsDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return Problems.Conflict("The record was changed by someone else. Reload it and try again.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Problems.Conflict("A record with the same unique value already exists.");
        }
    }
}

internal static class Paging
{
    public static (int Page, int Size) Normalize(int? page, int? pageSize) =>
        (Math.Max(page ?? 1, 1), Math.Clamp(pageSize ?? 50, 1, 200));
}

internal sealed class Errors
{
    private readonly Dictionary<string, string[]> _items = new();
    public bool Any => _items.Count > 0;
    public void Add(string field, string message) => _items[field] = new[] { message };
    public IResult Result() => Results.ValidationProblem(_items);

    private static readonly Regex CodePattern = new("^[A-Za-z0-9][A-Za-z0-9_-]{0,49}$", RegexOptions.Compiled);

    public string? Code(string field, string? value)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v) || !CodePattern.IsMatch(v))
        {
            Add(field, "Required. Letters, digits, '-' and '_' only, up to 50 characters.");
            return null;
        }
        return v;
    }

    public string? Text(string field, string? value, int max)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v) || v.Length > max)
        {
            Add(field, $"Required, up to {max} characters.");
            return null;
        }
        return v;
    }
}

internal static class Csv
{
    /// <summary>Quotes a cell and neutralises spreadsheet formulas (a leading = + - @ becomes harmless text).</summary>
    public static string Cell(string? value)
    {
        var v = value ?? "";
        if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
        if (v.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0) v = "\"" + v.Replace("\"", "\"\"") + "\"";
        return v;
    }
}

public sealed record StatusChange(long? ExpectedVersion, string? Reason);
