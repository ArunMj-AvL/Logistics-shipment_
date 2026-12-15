namespace Logistics.Core.Domain;

public static class ShipmentStatus
{
    /// <summary>Valid facts, but the warehouse has not yet confirmed readiness.</summary>
    public const string Draft = "Draft";

    /// <summary>Valid and warehouse-ready. Planning (P03) may use it.</summary>
    public const string ReadyForPlanning = "ReadyForPlanning";

    /// <summary>Withdrawn before any movement.</summary>
    public const string Cancelled = "Cancelled";
}

public static class ConnectionKinds
{
    public const string Manual = "MANUAL";
    public const string Csv = "CSV";
}

/// <summary>What happened to one shipment (one source message or one CSV shipment group).</summary>
public static class IntakeOutcome
{
    public const string Created = "Created";
    public const string Revised = "Revised";
    public const string Replay = "Replay";
    public const string Conflict = "Conflict";
    public const string Held = "Held";
    public const string MappingRequired = "MappingRequired";
    public const string Invalid = "Invalid";

    public static bool NeedsReview(string outcome) =>
        outcome is Conflict or Held or MappingRequired or Invalid;
}

public static class ReviewStates
{
    public const string None = "None";
    public const string Open = "Open";
    public const string Reviewed = "Reviewed";
}

public static class ReasonCodes
{
    public const string DivergentReplay = "DIVERGENT_REPLAY";
    public const string StaleRevision = "STALE_REVISION";
    public const string UnitMappingRequired = "UNIT_MAPPING_REQUIRED";
    public const string OriginSiteUnresolved = "ORIGIN_SITE_UNRESOLVED";
    public const string ShipmentSiteNotPermitted = "SHIPMENT_SITE_NOT_PERMITTED";
    public const string ShipmentCancelled = "SHIPMENT_CANCELLED";
    public const string InFlightAmendmentReview = "IN_FLIGHT_AMENDMENT_REVIEW";
}

/// <summary>
/// An authenticated source of shipment requests inside one organization (the manual desk, a warehouse file feed).
/// The identity of a shipment is always tenant + connection + external shipment id.
/// Real connections with their own credentials arrive with P09. P02 uses synthetic ones.
/// </summary>
public class SourceConnection
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>MANUAL or CSV.</summary>
    public string Kind { get; set; } = ConnectionKinds.Csv;

    public bool IsActive { get; set; } = true;
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Maps a unit as written by a source (for example "CS") to the base unit used for commitments (for example "CASE").</summary>
public class UnitMapping
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid ConnectionId { get; set; }

    /// <summary>Stored in upper case.</summary>
    public string SourceUnit { get; set; } = "";

    public string BaseUnit { get; set; } = "CASE";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>One accepted request for transport: the normalized, current commitment. History lives in <see cref="ShipmentRevision"/>.</summary>
public class Shipment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid ConnectionId { get; set; }
    public string ExternalShipmentId { get; set; } = "";
    public Guid OriginSiteId { get; set; }
    public string DestinationRef { get; set; } = "";

    public string Status { get; set; } = ShipmentStatus.Draft;

    /// <summary>The source revision currently applied, and its numeric order.</summary>
    public string CurrentSourceRevision { get; set; } = "";
    public long CurrentRevisionOrder { get; set; }
    public Guid? CurrentRevisionId { get; set; }

    public DateTimeOffset? WarehouseReadyAt { get; set; }

    /// <summary>The current promised window (offset-aware) and the site-style time zone it was given in.</summary>
    public DateTimeOffset WindowStart { get; set; }
    public DateTimeOffset WindowEnd { get; set; }
    public string WindowTimeZone { get; set; } = "";

    /// <summary>The original promise. Never changed after the first revision.</summary>
    public DateTimeOffset OriginalWindowStart { get; set; }
    public DateTimeOffset OriginalWindowEnd { get; set; }

    /// <summary>
    /// Hook for later phases. Set to true by pickup and custody (P04/P06). While true, a source change is
    /// held for a decision instead of rewriting the shipment. P02 never sets it.
    /// </summary>
    public bool PhysicalActivityStarted { get; set; }

    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<ShipmentLine> Lines { get; set; } = new();
}

public class ShipmentLine
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ShipmentId { get; set; }
    public Guid OrganizationId { get; set; }
    public string ExternalLineId { get; set; } = "";

    /// <summary>Current authorized quantity in the base unit.</summary>
    public decimal Quantity { get; set; }

    /// <summary>The first authorized quantity. Never changed.</summary>
    public decimal OriginalQuantity { get; set; }

    public string Unit { get; set; } = "CASE";
}

/// <summary>Immutable snapshot of one applied source revision. Together they are the source revision history.</summary>
public class ShipmentRevision
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ShipmentId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ConnectionId { get; set; }
    public string ExternalShipmentId { get; set; } = "";

    public string SourceRevision { get; set; } = "";
    public long RevisionOrder { get; set; }

    /// <summary>SHA-256 over the canonical facts (not over the message id). Same facts give the same fingerprint.</summary>
    public string PayloadFingerprint { get; set; } = "";

    public string? SourceMessageId { get; set; }

    /// <summary>The import receipt that applied this revision. A replay points back to it.</summary>
    public Guid ImportId { get; set; }

    public Guid OriginSiteId { get; set; }
    public string DestinationRef { get; set; } = "";
    public DateTimeOffset? WarehouseReadyAt { get; set; }
    public DateTimeOffset WindowStart { get; set; }
    public DateTimeOffset WindowEnd { get; set; }
    public string WindowTimeZone { get; set; } = "";

    /// <summary>JSON array of the normalized lines of this revision.</summary>
    public string LinesJson { get; set; } = "[]";

    public string? ChangeReason { get; set; }

    /// <summary>JSON array of what changed compared with the previous revision.</summary>
    public string ChangeSummaryJson { get; set; } = "[]";

    public Guid AppliedByUserId { get; set; }
    public DateTimeOffset AppliedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>The receipt of one submission (one manual request or one CSV file).</summary>
public class ShipmentImport
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid ConnectionId { get; set; }

    /// <summary>Manual or Csv.</summary>
    public string Channel { get; set; } = "";

    public string? FileName { get; set; }
    public string? FileSha256 { get; set; }

    public Guid SubmittedByUserId { get; set; }
    public string SubmittedByUserName { get; set; } = "";
    public DateTimeOffset SubmittedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Processed, or Rejected when the whole file was refused (nothing else was stored).</summary>
    public string Status { get; set; } = "Processed";

    public int RowCount { get; set; }
    public int CreatedCount { get; set; }
    public int RevisedCount { get; set; }
    public int ReplayCount { get; set; }
    public int ConflictCount { get; set; }
    public int HeldCount { get; set; }
    public int MappingRequiredCount { get; set; }
    public int InvalidCount { get; set; }

    public string? RejectReason { get; set; }
    public string? RejectDetail { get; set; }
    public string CorrelationId { get; set; } = "";
}

/// <summary>The decision recorded for one shipment (or CSV shipment group) inside a receipt. Nothing is dropped silently.</summary>
public class ShipmentImportItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ImportId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ConnectionId { get; set; }
    public string ExternalShipmentId { get; set; } = "";
    public string SourceRevision { get; set; } = "";

    /// <summary>The CSV row numbers (header is row 1) that make up this shipment, or "1" for manual.</summary>
    public string Rows { get; set; } = "";

    public string Outcome { get; set; } = IntakeOutcome.Invalid;

    /// <summary>JSON array of { code, path, message, row }.</summary>
    public string ReasonsJson { get; set; } = "[]";

    public Guid? ShipmentId { get; set; }
    public Guid? RevisionId { get; set; }
    public Guid? OriginSiteId { get; set; }
    public string? PayloadFingerprint { get; set; }

    /// <summary>For a replay or a conflict: the receipt that originally applied the matching revision.</summary>
    public Guid? OriginalImportId { get; set; }

    public Guid SubmittedByUserId { get; set; }

    public string ReviewState { get; set; } = ReviewStates.None;
    public string? ReviewNote { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public string? ReviewedByUserName { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }

    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
