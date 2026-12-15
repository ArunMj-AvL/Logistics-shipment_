using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Logistics.Core.Domain;

namespace Logistics.Web.Intake;

/// <summary>
/// The single set of intake rules. Manual requests and CSV groups both come through here (TL-G03).
/// Pure code: no database, so it behaves identically on both paths.
/// </summary>
internal static class IntakeValidator
{
    private static readonly HashSet<string> MappingCodes = new()
    {
        ReasonCodes.UnitMappingRequired, "UNKNOWN_TIME_ZONE", ReasonCodes.OriginSiteUnresolved, "AMBIGUOUS_LOCAL_TIME"
    };

    private static readonly Regex Id = new(@"^[A-Za-z0-9][A-Za-z0-9._:/-]{0,99}$", RegexOptions.Compiled);
    private static readonly Regex Revision = new(@"^\d{1,18}$", RegexOptions.Compiled);
    private static readonly Regex Quantity = new(@"^\d{1,12}(\.\d{1,3})?$", RegexOptions.Compiled);
    private static readonly Regex Rfc3339 = new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,3})?(Z|[+-]\d{2}:\d{2})$", RegexOptions.Compiled);
    private static readonly Regex NoOffset = new(@"^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(:\d{2}(\.\d{1,3})?)?$", RegexOptions.Compiled);

    public static ValidationResult Validate(IntakeRequest r, IReadOnlyDictionary<string, Site> sitesByCode,
        IReadOnlyDictionary<string, string> unitMap, int maxLines, int? headerRow)
    {
        var reasons = new List<Reason>();
        void Add(string code, string path, string message, int? row = null) =>
            reasons.Add(new Reason(code, path, message, row ?? headerRow));

        // identity
        var ext = r.ExternalShipmentId?.Trim();
        if (string.IsNullOrEmpty(ext) || !Id.IsMatch(ext))
            Add("INVALID_VALUE", "externalShipmentId", "Required. Letters, digits and . _ : / - only, up to 100 characters.");

        long order = 0;
        var rev = r.SourceRevision?.Trim();
        if (string.IsNullOrEmpty(rev) || !Revision.IsMatch(rev) || !long.TryParse(rev, out order))
            Add("INVALID_VALUE", "sourceRevision", "Required. A whole number (higher means newer).");

        var messageId = r.SourceMessageId?.Trim();
        if (messageId is { Length: > 200 }) Add("INVALID_VALUE", "sourceMessageId", "Up to 200 characters.");

        var changeReason = r.ChangeReason?.Trim();
        if (changeReason is { Length: > 500 }) Add("INVALID_VALUE", "changeReason", "Up to 500 characters.");

        // origin site: unknown AND not-permitted look the same, so nothing leaks
        Site? site = null;
        var siteRef = r.OriginSiteRef?.Trim();
        if (string.IsNullOrEmpty(siteRef)) Add("INVALID_VALUE", "originSiteRef", "Required.");
        else if (!sitesByCode.TryGetValue(siteRef, out site))
            Add(ReasonCodes.OriginSiteUnresolved, "originSiteRef", "The origin site is unknown, or you cannot submit for it. Map it before this can go to planning.");
        else if (!site.IsActive)
            Add("SITE_INACTIVE", "originSiteRef", "The origin site is inactive.");

        var dest = r.DestinationRef?.Trim();
        if (string.IsNullOrEmpty(dest) || dest.Length > 100)
            Add("INVALID_VALUE", "destinationRef", "Required, up to 100 characters.");

        // time zone and window
        var w = r.DeliveryWindow;
        TimeZoneInfo? tz = null;
        var zoneName = w?.TimeZone?.Trim();
        if (string.IsNullOrEmpty(zoneName)) Add("INVALID_VALUE", "deliveryWindow.timeZone", "Required (for example Asia/Kolkata).");
        else if (!TimeZoneInfo.TryFindSystemTimeZoneById(zoneName, out tz))
            Add("UNKNOWN_TIME_ZONE", "deliveryWindow.timeZone", "The time zone is not recognised. Map it before this can go to planning.");

        var hasStart = TryTime(w?.Start, "deliveryWindow.start", true, Add, out var start);
        var hasEnd = TryTime(w?.End, "deliveryWindow.end", true, Add, out var end);
        var hasReady = TryTime(r.WarehouseReadyAt, "warehouseReadyAt", false, Add, out var ready);

        if (hasStart && hasEnd && end <= start)
            Add("INVALID_WINDOW", "deliveryWindow.end", "The window must end after it starts.");
        if (tz is not null)
        {
            if (hasStart && tz.GetUtcOffset(start.UtcDateTime) != start.Offset)
                Add("OFFSET_ZONE_MISMATCH", "deliveryWindow.start", "The time offset does not match the time zone at that moment.");
            if (hasEnd && tz.GetUtcOffset(end.UtcDateTime) != end.Offset)
                Add("OFFSET_ZONE_MISMATCH", "deliveryWindow.end", "The time offset does not match the time zone at that moment.");
        }
        if (hasReady && hasEnd && ready > end)
            Add("READY_AFTER_WINDOW_END", "warehouseReadyAt", "The goods cannot be ready after the delivery window ends.");

        // lines
        var lines = new List<NormalizedLine>();
        if (r.Lines is null || r.Lines.Count == 0) Add("INVALID_VALUE", "lines", "At least one line is required.");
        else if (r.Lines.Count > maxLines) Add("TOO_MANY_LINES", "lines", $"At most {maxLines} lines per shipment.");
        else
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < r.Lines.Count; i++)
            {
                var l = r.Lines[i];
                var p = $"lines[{i}]";
                var lid = l.ExternalLineId?.Trim();
                if (string.IsNullOrEmpty(lid) || !Id.IsMatch(lid))
                    Add("INVALID_VALUE", $"{p}.externalLineId", "Required. Letters, digits and . _ : / - only.", l.Row);
                else if (!seen.Add(lid))
                    Add("DUPLICATE_LINE_ID", $"{p}.externalLineId", "This line id appears twice in the shipment.", l.Row);

                var q = l.Quantity?.Trim();
                decimal qty = 0;
                var qtyOk = !string.IsNullOrEmpty(q) && Quantity.IsMatch(q)
                            && decimal.TryParse(q, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out qty) && qty > 0;
                if (!qtyOk) Add("INVALID_VALUE", $"{p}.quantity", "Required. A positive number as text, up to 3 decimals.", l.Row);

                var unit = l.Unit?.Trim();
                string? baseUnit = null;
                if (string.IsNullOrEmpty(unit)) Add("INVALID_VALUE", $"{p}.unit", "Required.", l.Row);
                else if (!unitMap.TryGetValue(unit, out baseUnit))
                    Add(ReasonCodes.UnitMappingRequired, $"{p}.unit", "This unit has no mapping for this connection. Map it before this can go to planning.", l.Row);

                if (lid is not null && qtyOk && baseUnit is not null) lines.Add(new NormalizedLine(lid, qty, baseUnit));
            }
        }

        if (reasons.Count > 0)
        {
            var outcome = reasons.All(x => MappingCodes.Contains(x.Code)) ? IntakeOutcome.MappingRequired : IntakeOutcome.Invalid;
            return new ValidationResult(null, outcome, reasons);
        }

        var n = new Normalized(ext!, order, order.ToString(CultureInfo.InvariantCulture), site!.Id, site.Code, dest!,
            hasReady ? ready.ToUniversalTime() : null, start.ToUniversalTime(), end.ToUniversalTime(), zoneName!,
            lines.OrderBy(l => l.ExternalLineId, StringComparer.Ordinal).ToList(),
            string.IsNullOrEmpty(messageId) ? null : messageId, string.IsNullOrEmpty(changeReason) ? null : changeReason, "");
        return new ValidationResult(n with { Fingerprint = Fingerprint(n) }, IntakeOutcome.Created, reasons);
    }

    private static bool TryTime(string? text, string path, bool required, Action<string, string, string, int?> add, out DateTimeOffset value)
    {
        value = default;
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t))
        {
            if (required) add("INVALID_VALUE", path, "Required. RFC 3339 with an offset, for example 2026-11-21T11:00:00+05:30.", null);
            return false;
        }
        if (Rfc3339.IsMatch(t) && DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out value)) return true;
        if (NoOffset.IsMatch(t))
        {
            add("AMBIGUOUS_LOCAL_TIME", path, "The time has no offset, so the instant is ambiguous. Send an offset or resolve it in review.", null);
            return false;
        }
        add("INVALID_VALUE", path, "Not a valid RFC 3339 time with an offset.", null);
        return false;
    }

    /// <summary>SHA-256 over the canonical facts. The message id and reason are NOT part of it, so a re-send with a new message id is still the same revision.</summary>
    public static string Fingerprint(Normalized n)
    {
        static string T(DateTimeOffset? t) => t is null ? "" : t.Value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        sb.Append("v1|").Append(n.ExternalShipmentId).Append('|').Append(n.RevisionOrder).Append('|').Append(n.OriginSiteId)
          .Append('|').Append(n.DestinationRef).Append('|').Append(T(n.ReadyUtc)).Append('|').Append(T(n.StartUtc))
          .Append('|').Append(T(n.EndUtc)).Append('|').Append(n.TimeZone).Append('|');
        sb.Append(string.Join(";", n.Lines.Select(l => $"{l.ExternalLineId}:{Qty(l.Quantity)}:{l.Unit}")));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    public static string Qty(decimal q) => q.ToString("0.###", CultureInfo.InvariantCulture);
}
