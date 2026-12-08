namespace Logistics.Core.Domain;

/// <summary>
/// Synthetic development role baseline for P01.
/// TL-OQ-01 (the real customer duty matrix) is still open, so these are not final customer roles.
/// </summary>
public static class Roles
{
    public const string OrganizationAdministrator = "OrganizationAdministrator";
    public const string PlannerDispatcher = "PlannerDispatcher";
    public const string RestrictedDriver = "RestrictedDriver";
    public const string ReadOnlyAuditor = "ReadOnlyAuditor";

    public static readonly IReadOnlyList<string> All = new[]
    {
        OrganizationAdministrator,
        PlannerDispatcher,
        RestrictedDriver,
        ReadOnlyAuditor,
    };

    public static bool IsKnown(string role) => All.Contains(role);
}
