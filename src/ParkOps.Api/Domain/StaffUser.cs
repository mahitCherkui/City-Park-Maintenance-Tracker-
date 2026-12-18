namespace ParkOps.Api.Domain;

public class StaffUser
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = StaffRoles.Staff;
    public int? CrewId { get; set; }
    public Crew? Crew { get; set; }
    public bool Active { get; set; } = true;
}
