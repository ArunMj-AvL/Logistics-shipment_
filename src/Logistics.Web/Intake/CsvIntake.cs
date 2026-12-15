using System.Text;

namespace Logistics.Web.Intake;

/// <summary>One shipment inside a CSV file: all rows with the same external shipment id and revision.</summary>
public sealed record IntakeGroup(IntakeRequest Request, string Rows, int FirstRow, List<Reason> PreReasons);

public sealed record CsvFailure(string Code, string Detail);

/// <summary>
/// Reads the canonical CSV. Columns (header row required, names are not case sensitive):
/// source_message_id, external_shipment_id, source_revision, origin_site, destination, warehouse_ready_at,
/// window_start, window_end, time_zone, external_line_id, quantity, unit, change_reason (optional).
/// Row 1 is the header, data starts at row 2. The same row numbers appear in every review message.
/// </summary>
internal static class CsvIntake
{
    private static readonly string[] Required =
    {
        "external_shipment_id", "source_revision", "origin_site", "destination", "window_start", "window_end",
        "time_zone", "external_line_id", "quantity", "unit"
    };

    private static readonly string[] HeaderFields =
    {
        "source_message_id", "origin_site", "destination", "warehouse_ready_at", "window_start", "window_end",
        "time_zone", "change_reason"
    };

    public static (List<IntakeGroup>? Groups, int DataRows, CsvFailure? Failure) Parse(string text, int maxRows)
    {
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var records = new List<List<string>>();
        var fail = Split(text, records);
        if (fail is not null) return (null, 0, fail);
        if (records.Count == 0) return (null, 0, new CsvFailure("EMPTY_FILE", "The file has no header row."));

        var header = records[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        if (header.Distinct().Count() != header.Count)
            return (null, 0, new CsvFailure("MALFORMED_CSV", "The header has a repeated column name."));
        var missing = Required.Where(c => !header.Contains(c)).ToList();
        if (missing.Count > 0)
            return (null, 0, new CsvFailure("MISSING_COLUMNS", "Missing column(s): " + string.Join(", ", missing)));

        var dataRows = records.Count - 1;
        if (dataRows == 0) return (null, 0, new CsvFailure("EMPTY_FILE", "The file has a header but no data rows."));
        if (dataRows > maxRows)
            return (null, dataRows, new CsvFailure("FILE_TOO_MANY_ROWS", $"The file has {dataRows} data rows. The limit is {maxRows}."));

        var index = header.Select((h, i) => (h, i)).ToDictionary(x => x.h, x => x.i);
        for (var i = 1; i < records.Count; i++)
            if (records[i].Count != header.Count)
                return (null, dataRows, new CsvFailure("MALFORMED_CSV", $"Row {i + 1} has {records[i].Count} fields, expected {header.Count}."));

        string Cell(List<string> row, string col) => index.TryGetValue(col, out var ix) ? row[ix].Trim() : "";

        var order = new List<(string Ext, string Rev)>();
        var members = new Dictionary<(string, string), List<int>>();
        for (var i = 1; i < records.Count; i++)
        {
            var key = (Cell(records[i], "external_shipment_id"), Cell(records[i], "source_revision"));
            if (!members.TryGetValue(key, out var list)) { members[key] = list = new List<int>(); order.Add(key); }
            list.Add(i);
        }

        var groups = new List<IntakeGroup>();
        foreach (var key in order)
        {
            var idx = members[key];
            var first = records[idx[0]];
            var pre = new List<Reason>();
            foreach (var f in HeaderFields)
            {
                var baseline = Cell(first, f);
                foreach (var i in idx.Skip(1))
                {
                    if (Cell(records[i], f) == baseline) continue;
                    pre.Add(new Reason("INCONSISTENT_HEADER_FIELDS", f,
                        $"Row {i + 1} gives a different '{f}' than row {idx[0] + 1} for the same shipment and revision.", i + 1));
                    break;
                }
            }
            var req = new IntakeRequest
            {
                SourceMessageId = Cell(first, "source_message_id"),
                ExternalShipmentId = key.Ext,
                SourceRevision = key.Rev,
                OriginSiteRef = Cell(first, "origin_site"),
                DestinationRef = Cell(first, "destination"),
                WarehouseReadyAt = Cell(first, "warehouse_ready_at"),
                DeliveryWindow = new IntakeWindow(Cell(first, "window_start"), Cell(first, "window_end"), Cell(first, "time_zone")),
                ChangeReason = Cell(first, "change_reason"),
                Lines = idx.Select(i => new IntakeLine(Cell(records[i], "external_line_id"), Cell(records[i], "quantity"),
                    Cell(records[i], "unit"), i + 1)).ToList()
            };
            groups.Add(new IntakeGroup(req, Compress(idx.Select(i => i + 1)), idx[0] + 1, pre));
        }

        // Apply older revisions first so a file holding revision 1 and 2 behaves like two messages in order.
        var sorted = groups
            .OrderBy(g => long.TryParse(g.Request.SourceRevision, out var r) ? r : long.MaxValue)
            .ThenBy(g => g.FirstRow).ToList();
        return (sorted, dataRows, null);
    }

    private static CsvFailure? Split(string text, List<List<string>> records)
    {
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var started = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(c);
                continue;
            }
            switch (c)
            {
                case '"' when field.Length == 0: inQuotes = true; started = true; break;
                case '"': return new CsvFailure("MALFORMED_CSV", $"A quote appears inside an unquoted value (record {records.Count + 1}).");
                case ',': row.Add(field.ToString()); field.Clear(); started = true; break;
                case '\r': break;
                case '\n':
                    if (started || field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); records.Add(row); }
                    row = new List<string>(); field.Clear(); started = false; break;
                default: field.Append(c); started = true; break;
            }
        }
        if (inQuotes) return new CsvFailure("MALFORMED_CSV", "A quoted value is not closed.");
        if (started || field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); records.Add(row); }
        return null;
    }

    /// <summary>[2,3,4,7] becomes "2-4,7".</summary>
    private static string Compress(IEnumerable<int> rows)
    {
        var parts = new List<string>();
        int? start = null, prev = null;
        void Flush() { if (start is null) return; parts.Add(start == prev ? $"{start}" : $"{start}-{prev}"); }
        foreach (var r in rows)
        {
            if (prev is not null && r == prev + 1) { prev = r; continue; }
            Flush(); start = r; prev = r;
        }
        Flush();
        var s = string.Join(",", parts);
        return s.Length <= 200 ? s : s[..197] + "...";
    }
}
