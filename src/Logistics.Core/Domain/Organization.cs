namespace Logistics.Core.Domain;

/// <summary>A tenant. Organization is the security boundary: its data is never visible to another organization.</summary>
public class Organization
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A depot or facility inside one organization. Site narrows what a user can see.</summary>
public class Site
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>IANA time zone name, for example "Asia/Kolkata".</summary>
    public string TimeZoneId { get; set; } = "";

    public bool IsActive { get; set; } = true;

    /// <summary>Optimistic concurrency version. Increases by one on every successful change.</summary>
    public long Version { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
