using Logistics.Core.Data;
using Logistics.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Logistics.Web.Seeding;

/// <summary>
/// Synthetic source connections and unit mappings (TL-OQ-02 is open, so the real source rules are not known yet).
/// Safe to run on every start: it only adds what is missing. Development and Testing only.
/// DIST-A: MANUAL, WH1, WH2 (two independent file feeds). CARRIER-B: MANUAL, WH1.
/// </summary>
public static class IntakeSeeder
{
    public static async Task SeedAsync(LogisticsDbContext db, CancellationToken ct = default)
    {
        var plan = new Dictionary<string, string[]>
        {
            ["DIST-A"] = new[] { "MANUAL", "WH1", "WH2" },
            ["CARRIER-B"] = new[] { "MANUAL", "WH1" }
        };

        foreach (var (orgCode, connectionCodes) in plan)
        {
            var org = await db.Organizations.FirstOrDefaultAsync(o => o.Code == orgCode, ct);
            if (org is null) continue;

            foreach (var code in connectionCodes)
            {
                var conn = await db.SourceConnections.FirstOrDefaultAsync(c => c.OrganizationId == org.Id && c.Code == code, ct);
                if (conn is null)
                {
                    conn = new SourceConnection
                    {
                        OrganizationId = org.Id, Code = code,
                        Name = code == "MANUAL" ? "Manual shipment desk (synthetic)" : $"Warehouse file feed {code} (synthetic)",
                        Kind = code == "MANUAL" ? ConnectionKinds.Manual : ConnectionKinds.Csv
                    };
                    db.SourceConnections.Add(conn);
                }

                var wanted = code == "MANUAL" ? new[] { "CASE" } : new[] { "CASE", "CS" };
                foreach (var unit in wanted)
                {
                    var exists = await db.UnitMappings.AnyAsync(m => m.ConnectionId == conn.Id && m.SourceUnit == unit, ct);
                    if (!exists)
                        db.UnitMappings.Add(new UnitMapping
                        {
                            OrganizationId = org.Id, ConnectionId = conn.Id, SourceUnit = unit, BaseUnit = "CASE"
                        });
                }
            }
        }
        await db.SaveChangesAsync(ct);
    }
}
