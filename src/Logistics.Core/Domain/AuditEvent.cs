namespace Logistics.Core.Domain;

/// <summary>
/// Append-only record of a business change. Written in the same transaction as the change.
/// There is no update or delete path for this record anywhere in the application.
/// The numeric Id gives the order of events.
/// </summary>
public class AuditEvent
{
    public long Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;

    public Guid? ActorUserId { get; set; }
    public string ActorUserName { get; set; } = "";

    /// <summary>For example "vehicle.deactivate".</summary>
    public string Action { get; set; } = "";

    public string EntityType { get; set; } = "";
    public Guid EntityId { get; set; }

    /// <summary>Version of the entity after the change.</summary>
    public long EntityVersion { get; set; }

    public Guid? OrganizationId { get; set; }
    public Guid? SiteId { get; set; }

    public string? Reason { get; set; }
    public string CorrelationId { get; set; } = "";
}
