namespace Logistics.Core.Domain;

/// <summary>
/// A synthetic development sign-in identity. Holds identity only: no organization, site or role.
/// What the user may do comes from Membership records, read on every protected request.
/// </summary>
public class UserAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";

    /// <summary>Password hash only. Never store a plain password.</summary>
    public string PasswordHash { get; set; } = "";

    public bool IsEnabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// The server-side grant: this user has this role in this organization,
/// either for all sites or for the listed sites. This record is the authority for access.
/// </summary>
public class Membership
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserAccountId { get; set; }
    public Guid OrganizationId { get; set; }
    public string Role { get; set; } = "";

    /// <summary>True means all sites of the organization. False means only the sites in <see cref="Sites"/>.</summary>
    public bool AllSites { get; set; }

    /// <summary>Set when access is revoked. A revoked membership grants nothing.</summary>
    public DateTimeOffset? RevokedAt { get; set; }

    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<MembershipSite> Sites { get; set; } = new();
}

/// <summary>One site a membership is limited to. The site must belong to the same organization as the membership.</summary>
public class MembershipSite
{
    public Guid MembershipId { get; set; }
    public Guid SiteId { get; set; }
    public Guid OrganizationId { get; set; }
}
