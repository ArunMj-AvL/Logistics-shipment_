using System.Text.Json;

namespace Logistics.Web.Intake;

/// <summary>One line of a request. Row is the CSV row number (null for a manual request).</summary>
public sealed record IntakeLine(string? ExternalLineId, string? Quantity, string? Unit, int? Row = null);

public sealed record IntakeWindow(string? Start, string? End, string? TimeZone);

/// <summary>
/// The ONE request shape used by both the manual form/API and the CSV import.
/// The CSV reader builds exactly this record, then both paths run the same validator and the same processor.
/// </summary>
public sealed record IntakeRequest
{
    public string? Organization { get; init; }
    public string? Connection { get; init; }
    public string? SourceMessageId { get; init; }
    public string? ExternalShipmentId { get; init; }
    public string? SourceRevision { get; init; }
    public string? OriginSiteRef { get; init; }
    public string? DestinationRef { get; init; }
    public string? WarehouseReadyAt { get; init; }
    public IntakeWindow? DeliveryWindow { get; init; }
    public List<IntakeLine>? Lines { get; init; }
    public string? ChangeReason { get; init; }
}

/// <summary>A safe, machine-readable explanation. Never contains secrets or other tenants' data.</summary>
public sealed record Reason(string Code, string Path, string Message, int? Row);

public sealed record NormalizedLine(string ExternalLineId, decimal Quantity, string Unit);

public sealed record Normalized(
    string ExternalShipmentId, long RevisionOrder, string SourceRevision,
    Guid OriginSiteId, string OriginSiteCode, string DestinationRef,
    DateTimeOffset? ReadyUtc, DateTimeOffset StartUtc, DateTimeOffset EndUtc, string TimeZone,
    List<NormalizedLine> Lines, string? SourceMessageId, string? ChangeReason, string Fingerprint);

public sealed record ValidationResult(Normalized? Value, string Outcome, List<Reason> Reasons);

public sealed record LineSnapshot(string ExternalLineId, string Quantity, string Unit);
public sealed record Change(string Field, string? Before, string? After);

public static class IntakeJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static List<T> ReadList<T>(string json) =>
        JsonSerializer.Deserialize<List<T>>(json, Options) ?? new List<T>();
}

/// <summary>Limits for file imports. Read from the "Intake" configuration section, validated when the app starts.</summary>
public sealed record IntakeLimits(int MaxFileBytes, int MaxRows, int MaxLinesPerShipment)
{
    public static IntakeLimits From(IConfiguration config)
    {
        var s = config.GetSection("Intake");
        return new IntakeLimits(
            Read(s["MaxFileBytes"], 262_144, 1_024, 5_000_000, "Intake:MaxFileBytes"),
            Read(s["MaxRows"], 500, 1, 5_000, "Intake:MaxRows"),
            Read(s["MaxLinesPerShipment"], 100, 1, 1_000, "Intake:MaxLinesPerShipment"));
    }

    private static int Read(string? raw, int fallback, int min, int max, string name)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (!int.TryParse(raw, out var v) || v < min || v > max)
            throw new InvalidOperationException($"{name} must be a whole number from {min} to {max}.");
        return v;
    }
}
