using ParkOps.Api.Domain;
using ParkOps.Api.Services;
using static ParkOps.Api.Services.CrewRecommender;

namespace ParkOps.Api.Tests;

public class CrewRecommenderTests
{
    private static readonly ServiceRequest Job = new() { Category = IssueCategory.Lighting, Latitude = 40.0100, Longitude = -105.2700 };

    private static Crew CrewAt(double lat, double lon, int shift = 480) =>
        new() { Id = 1, Name = "c", DepotLatitude = lat, DepotLongitude = lon, ShiftMinutes = shift };

    [Fact]
    public void Closer_idle_crew_scores_higher()
    {
        var near = Score(CrewAt(40.0105, -105.2705), Job, [], 30);
        var far = Score(CrewAt(40.0600, -105.2000), Job, [], 30);
        Assert.True(near.Score > far.Score);
        Assert.InRange(near.Score, 79, 80); // ~full proximity + full capacity, no synergy
    }

    [Fact]
    public void Existing_nearby_job_counts_as_an_anchor_and_adds_synergy()
    {
        var crew = CrewAt(40.0600, -105.2000); // depot far away
        var withNearbyWork = Score(crew, Job, [new(IssueCategory.Restroom, new(40.0102, -105.2702))], 30);
        var idle = Score(crew, Job, [], 30);

        Assert.True(withNearbyWork.DistanceKm < 0.1);
        Assert.True(withNearbyWork.Score > idle.Score);
        Assert.Contains(withNearbyWork.Reasons, r => r.Contains("already on their route"));
    }

    [Fact]
    public void Overloaded_crew_loses_capacity_points_and_is_flagged()
    {
        var jobs = Enumerable.Range(0, 6)
            .Select(i => new AssignedJob(IssueCategory.FallenTree, new(40.05 + i * 0.001, -105.21)))
            .ToList(); // 6 x 120 min = 720 > 480
        var busy = Score(CrewAt(40.0105, -105.2705), Job, jobs, 30);

        Assert.False(busy.FitsToday);
        Assert.Equal(720, busy.CommittedMinutes);
        Assert.Contains(busy.Reasons, r => r.StartsWith("Over capacity"));
        Assert.True(busy.Score < Score(CrewAt(40.0105, -105.2705), Job, [], 30).Score - 39);
    }

    [Fact]
    public void Score_stays_within_bounds()
    {
        var jobs = Enumerable.Range(0, 5).Select(_ => new AssignedJob(IssueCategory.Litter, Job.Location)).ToList();
        var s = Score(CrewAt(Job.Latitude, Job.Longitude), Job, jobs, 30);
        Assert.InRange(s.Score, 0, 100);
    }
}
