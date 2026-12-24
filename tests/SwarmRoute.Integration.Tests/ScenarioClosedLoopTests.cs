using Microsoft.Extensions.Logging.Abstractions;
using SwarmRoute.Host.Adapters;
using SwarmRoute.PathPlanning.Domain.Shared.Enums;
using SwarmRoute.Simulation.Application;
using Xunit;

namespace SwarmRoute.Integration.Tests;

/// <summary>
/// (v4 SwarmRoute Lab — ScenarioBench) Obstacle maps driven through the REAL engine: a walled / pillared field is
/// still planned collision-free, every start/goal lands on a free cell, <see cref="ScenarioKind.Open"/> is
/// byte-identical to an unscenarioed run, and over-packing a scenario fails with a clear error.
/// </summary>
public sealed class ScenarioClosedLoopTests
{
    private static SimulationService Svc() =>
        new(new GridFieldFactory(), new FleetLoopDriver(), new InMemorySimulationEngineFactory(),
            NullLogger<SimulationService>.Instance);

    private static SimulationResultDto Run(int w, int h, int agv, int seed, PlannerKind p, ScenarioKind scenario) =>
        Svc().RunAsync(new SimulationRequest(w, h, agv, seed, p, Scenario: scenario)).GetAwaiter().GetResult();

    private static string Timeline(SimulationResultDto r) =>
        string.Join(";", r.Timeline.Frames.Select(f =>
            $"{f.Tick}:" + string.Join(",", f.Positions.OrderBy(p => p.AgentId, StringComparer.Ordinal).Select(p => $"{p.AgentId}@{p.SiteId}"))));

    [Fact]
    public void Open_scenario_is_byte_identical_to_an_unscenarioed_run()
    {
        var open = Run(8, 8, 6, 7, PlannerKind.Sipp, ScenarioKind.Open);
        var plain = Svc().RunAsync(new SimulationRequest(8, 8, 6, 7, PlannerKind.Sipp)).GetAwaiter().GetResult();

        Assert.Equal(Timeline(plain), Timeline(open));
    }

    [Theory]
    [InlineData(ScenarioKind.Bottleneck)]
    [InlineData(ScenarioKind.Obstacles)]
    public void Obstacle_scenarios_are_collision_free_and_carve_the_field(ScenarioKind scenario)
    {
        var r = Run(10, 8, 8, 3, PlannerKind.Sipp, scenario);

        Assert.Equal(0, r.Stats.Collisions);
        Assert.NotEqual("CollisionDetected", r.Stats.Status);
        Assert.True(r.Field.Sites.Count < 10 * 8, "obstacles remove cells from the field");

        // Every agent's start and goal is a real (free) control point — never an obstacle.
        var siteIds = r.Field.Sites.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        Assert.All(r.Agents, a =>
        {
            Assert.Contains(a.StartSiteId, siteIds);
            Assert.Contains(a.GoalSiteId, siteIds);
        });
    }

    [Fact]
    public void Over_packing_a_scenario_fails_with_a_clear_error()
    {
        // 6×6 Obstacles = 9 pillars → 27 free cells; 14 AGVs need 28 starts/goals → rejected before the run.
        var ex = Assert.Throws<ArgumentException>(() => Run(6, 6, 14, 1, PlannerKind.Sipp, ScenarioKind.Obstacles));
        Assert.Contains("free cell", ex.Message);
    }

    [Fact]
    public void Imported_MovingAI_map_sets_the_field_and_runs_collision_free()
    {
        // 8 columns × 6 rows with a wall at column 3 open only on row 2; the request's 4×4 size is replaced.
        const string map = "type octile\nheight 6\nwidth 8\nmap\n" +
            "...@....\n...@....\n........\n...@....\n...@....\n...@....\n";

        var r = Svc().RunAsync(new SimulationRequest(4, 4, 6, 3, PlannerKind.Sipp, MovingAiMap: map))
            .GetAwaiter().GetResult();

        Assert.Equal(8, r.Field.Width);
        Assert.Equal(6, r.Field.Height);
        Assert.Equal(8 * 6 - 5, r.Field.Sites.Count);
        Assert.DoesNotContain(r.Field.Sites, s => s.Id == "r0c3");
        Assert.Equal(0, r.Stats.Collisions);
        Assert.NotEqual("CollisionDetected", r.Stats.Status);
    }

    [Fact]
    public void Malformed_MovingAI_map_fails_with_a_clear_error()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            Svc().RunAsync(new SimulationRequest(4, 4, 2, 1, PlannerKind.Sipp, MovingAiMap: "not a map"))
                .GetAwaiter().GetResult());
        Assert.Contains("MovingAI", ex.Message);
    }

    private const string WalledMap = "type octile\nheight 6\nwidth 8\nmap\n" +
        "...@....\n...@....\n........\n...@....\n...@....\n...@....\n";

    private static string Scen(params (int StartX, int StartY, int GoalX, int GoalY)[] tasks)
        => "version 1\n" + string.Concat(tasks.Select(t =>
            $"0\twalled.map\t8\t6\t{t.StartX}\t{t.StartY}\t{t.GoalX}\t{t.GoalY}\t1.0\n"));

    [Fact]
    public void Imported_MovingAI_scenario_fixes_each_AGVs_start_and_goal()
    {
        // Three tasks; the fleet of two runs the first two. AGV 2's goal is AGV 1's start, as benchmarks allow.
        var scen = Scen((0, 0, 7, 5), (7, 0, 0, 0), (1, 1, 6, 1));

        var r = Svc().RunAsync(new SimulationRequest(4, 4, 2, 99, PlannerKind.Sipp,
                MovingAiMap: WalledMap, MovingAiScenario: scen))
            .GetAwaiter().GetResult();

        Assert.Equal(new[] { "r0c0", "r0c7" }, r.Agents.Select(a => a.StartSiteId));
        Assert.Equal(new[] { "r5c7", "r0c0" }, r.Agents.Select(a => a.GoalSiteId));
        Assert.Equal(0, r.Stats.Collisions);
        Assert.Equal("Completed", r.Stats.Status);
    }

    [Fact]
    public void Invalid_MovingAI_scenario_fails_with_a_clear_error()
    {
        SimulationRequest Request(string scen, string? map = WalledMap, int agvs = 2)
            => new(4, 4, agvs, 1, PlannerKind.Sipp, MovingAiMap: map, MovingAiScenario: scen);
        string Error(SimulationRequest request)
            => Assert.Throws<ArgumentException>(() => Svc().RunAsync(request).GetAwaiter().GetResult()).Message;

        Assert.Contains("requires MovingAiMap", Error(Request(Scen((0, 0, 1, 1), (1, 0, 2, 1)), map: null)));
        Assert.Contains("1 task(s)", Error(Request(Scen((0, 0, 1, 1)))));
        Assert.Contains("'r0c3'", Error(Request(Scen((0, 0, 1, 1), (3, 0, 2, 1)))));
        Assert.Contains("share a start or a goal", Error(Request(Scen((0, 0, 1, 1), (0, 0, 2, 1)))));
    }
}
