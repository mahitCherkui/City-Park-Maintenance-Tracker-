namespace ParkOps.Api.Domain;

public enum IssueCategory
{
    Litter,
    Graffiti,
    BrokenPlayEquipment,
    Lighting,
    Vegetation,
    Irrigation,
    Restroom,
    TrailDamage,
    FallenTree,
    Vandalism,
    Other
}

public enum RequestStatus
{
    Submitted,
    Triaged,
    Assigned,
    InProgress,
    Resolved,
    Closed,
    Rejected,
    Duplicate
}

public enum RequestSource
{
    Resident,
    Preventive
}

public static class StaffRoles
{
    public const string Staff = "Staff";
    public const string Supervisor = "Supervisor";
}
