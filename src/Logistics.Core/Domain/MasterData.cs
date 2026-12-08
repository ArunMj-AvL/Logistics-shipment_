namespace Logistics.Core.Domain;

/// <summary>A vehicle owned by an organization and based at one site.</summary>
public class Vehicle
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid SiteId { get; set; }
    public string Code { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>Unit of the capacity, for example "CASE".</summary>
    public string CapacityUnit { get; set; } = "CASE";

    public decimal CapacityQuantity { get; set; }

    /// <summary>Inactive vehicles are not eligible for new work. P03 and P04 use this.</summary>
    public bool IsActive { get; set; } = true;

    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A driver record. Synthetic names only. May link to a sign-in identity for the restricted driver role.</summary>
public class Driver
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid SiteId { get; set; }
    public string Code { get; set; } = "";
    public string FullName { get; set; } = "";

    /// <summary>Optional link to the sign-in identity of this driver.</summary>
    public Guid? UserAccountId { get; set; }

    public bool IsActive { get; set; } = true;
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Opening hours of a site for one weekday, in the site's local time.</summary>
public class OperatingCalendar
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid SiteId { get; set; }
    public DayOfWeek DayOfWeek { get; set; }
    public TimeOnly OpensAt { get; set; }
    public TimeOnly ClosesAt { get; set; }
}
