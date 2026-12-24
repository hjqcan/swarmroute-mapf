using SwarmRoute.Liveness.Application.Contract.Policy;
using Microsoft.Extensions.Logging.Abstractions;
using SwarmRoute.Host.Adapters;
using SwarmRoute.PathPlanning.Domain.Shared.Enums;
using SwarmRoute.Simulation.Application;
using Xunit;

namespace SwarmRoute.Integration.Tests;

/// <summary>
/// (v4 ScenarioBench) The benchmark runner through the REAL engine: one row per configuration and fleet size,
/// aggregated over the scenario files, with invalid requests rejected with a clear error.
/// </summary>
public sealed class BenchmarkServiceTests
{
    private const string Map = "type octile\nheight 6\nwidth 8\nmap\n" +
        "...@....\n...@....\n........\n...@....\n...@....\n...@....\n";

    private static readonly BenchmarkScenarioFile ScenarioA = new("a.scen",
        "version 1\n0\tm.map\t8\t6\t0\t0\t7\t5\t1\n0\tm.map\t8\t6\t7\t0\t0\t5\t1\n");
    private static readonly BenchmarkScenarioFile ScenarioB = new("b.scen",
        "version 1\n0\tm.map\t8\t6\t1\t1\t6\t1\t1\n0\tm.map\t8\t6\t6\t4\t1\t4\t1\n");

    private static BenchmarkService Svc() =>
        new(new SimulationService(new GridFieldFactory(), new FleetLoopDriver(), new InMemorySimulationEngineFactory(),
            NullLogger<SimulationService>.Instance));

    private static BenchmarkRequest Request(
        IReadOnlyList<BenchmarkScenarioFile>? scenarios = null,
        IReadOnlyList<int>? fleetSizes = null,
        IReadOnlyList<BenchmarkConfiguration>? configurations = null,
        string map = Map)
        => new(
            map,
            scenarios ?? [ScenarioA, ScenarioB],
            fleetSizes ?? [1, 2],
            configurations ?? [new("dijkstra", PlannerKind.Dijkstra), new("sipp+pibt", PlannerKind.Sipp, JointResolverKind.Pibt)]);

    [Fact]
    public async Task Each_configuration_and_fleet_size_gets_a_row_aggregated_over_the_scenarios()
    {
        var result = await Svc().RunAsync(Request());

        Assert.Equal(
            new[] { ("dijkstra", 1), ("dijkstra", 2), ("sipp+pibt", 1), ("sipp+pibt", 2) },
            result.Rows.Select(row => (row.Configuration, row.FleetSize)));
        Assert.All(result.Rows, row =>
        {
            Assert.Equal(2, row.Instances);
            Assert.Equal(2, row.Solved);
            Assert.Equal(1.0, row.SuccessRate);
            Assert.True(row.MeanMakespanTicks > 0);
            Assert.True(row.MeanFlowtimeTicks >= row.MeanMakespanTicks);
            Assert.True(row.MeanRuntimeMs >= 0);
        });

        // A single AGV's flowtime is its arrival tick: 12 hops in a.scen (r0c0 -> r5c7 through the gap on row 2) and
        // 7 in b.scen (r1c1 -> r1c6 detours down to the gap and back up).
        var single = result.Rows.First(row => row.FleetSize == 1);
        Assert.Equal((12 + 7) / 2.0, single.MeanFlowtimeTicks);
    }

    [Fact]
    public async Task Invalid_requests_fail_with_a_clear_error()
    {
        async Task<string> Error(BenchmarkRequest request)
            => (await Assert.ThrowsAsync<ArgumentException>(() => Svc().RunAsync(request))).Message;

        Assert.Contains("MovingAiMap", await Error(Request(map: " ")));
        Assert.Contains("at least one scenario", await Error(Request(scenarios: [])));
        Assert.Contains("fleet size", await Error(Request(fleetSizes: [2, 0])));
        Assert.Contains("at least one named configuration", await Error(Request(configurations: [])));
        Assert.Contains("unique", await Error(Request(
            configurations: [new("same", PlannerKind.Dijkstra), new("same", PlannerKind.Sipp)])));
        Assert.Contains("2 task(s)", await Error(Request(fleetSizes: [3])));
    }
}
