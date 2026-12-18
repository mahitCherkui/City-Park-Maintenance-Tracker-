namespace ParkOps.Api.Services;

/// <summary>
/// Keys for the business clock. Domain logic (SLAs, ageing, analytics windows) reads time from a
/// keyed <see cref="TimeProvider"/> so tests can freeze or fast-forward business time without
/// also freezing infrastructure timers such as HTTP retry back-off.
/// </summary>
public static class Clocks
{
    public const string Domain = "domain";
}
