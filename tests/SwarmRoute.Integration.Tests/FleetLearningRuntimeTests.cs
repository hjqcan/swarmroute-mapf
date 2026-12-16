using SwarmRoute.Dispatch.Application;
using SwarmRoute.Dispatch.Application.Contract;
using SwarmRoute.Dispatch.Domain;
using SwarmRoute.Dispatch.Domain.Shared;
using SwarmRoute.Simulation.Application;
using SwarmRoute.SpatioTemporal.Kernel;

namespace SwarmRoute.Integration.Tests;

public sealed class FleetLearningRuntimeTests
{
    private const string Dock = "r0c1";

    private static TransportTask Job(string id, long release = 0) => new(id, Dock, 1, release, null);

    private static LifelongRuntime Collect(IReadOnlyList<TransportTask> tasks, long horizon)
    {
        var station = new StationDefinition("ws", Dock, [], new HashSet<ResourceRef>(), 1, StationType.NonBlocking);
        return new LifelongRuntime(new PriorityTaskDispatcher(), tasks,
            new Dictionary<string, StationDefinition> { [Dock] = station },
            new GridFieldFactory().BuildGrid(2, 1).Graph, horizon,
            new EtaTaskDispatcher(DispatchEtaMode.Collect, null),
            new EtaScope("simulation", "site", "map", "v1", DurationUnit.FleetTick));
    }

    [Fact]
    public void Same_tick_commitments_first_arrival_and_retasking_follow_the_effective_assignment()
    {
        var run = Collect([Job("a"), Job("b"), Job("c"), Job("d", 7), Job("e", 9), Job("future", 12)], 10);
        run.AdvanceReleases(1);
        run.TryAssignNext("A", "r0c0", 1);
        run.TryAssignNext("B", "r0c0", 1);
        run.RecordDockArrival("B", "another-dock", 2);
        run.RecordDockArrival("A", Dock, 5);
        run.RecordDockArrival("A", Dock, 6);
        run.AdvanceReleases(6);
        run.TryAssignNext("C", "r0c0", 6); // B inbound, A already docked.
        run.AdvanceReleases(8);
        run.CompleteActiveTask("A", 8);
        run.TryAssignNext("A", "r0c0", 8);
        run.AdvanceReleases(10);
        run.RecordDockArrival("A", Dock, 10);

        var report = run.BuildLearningReport(DispatchEtaMode.Collect, null, null);
        var entries = report.Observations;
        Assert.Equal(new long[] { 1, 2, 3, 4 }, entries.Select(o => o.Decision.Snapshot.DecisionId));
        Assert.Equal(new[] { "a", "b", "c", "d" }, entries.Select(o => o.Decision.Assignment.Task.TaskId));
        Assert.Equal(new[] { 0, 1, 1, 2 }, entries.Select(o => o.Decision.Snapshot.Candidates[0].InboundCount));
        Assert.Equal(new long?[] { 5, null, null, 10 }, entries.Select(o => o.DockTick));
        Assert.Equal(new long?[] { 8, null, null, null }, entries.Select(o => o.CompletedTick));
        Assert.Equal(4, report.P95AssignToDockTicks);
        Assert.Equal(5, report.P95ReleaseToDockTicks);
        Assert.Equal(2, report.Censored);
        Assert.Equal(4, report.UnfinishedCount); // Three active and one pending. The future job is excluded.
        Assert.Equal(1, report.OldestPendingAgeTicks);
    }

    [Fact]
    public void Rejected_assignment_is_pending_at_an_early_stop_and_has_no_observation()
    {
        var run = Collect([new TransportTask("missing", "r0c0", 1, 1, null), Job("later", 9)], 50);
        run.AdvanceReleases(4);
        Assert.Null(run.TryAssignNext("A", "r0c0", 4));

        var report = run.BuildLearningReport(DispatchEtaMode.Collect, null, null);
        Assert.Empty(report.Observations);
        Assert.Equal(4, report.HorizonTicks);
        Assert.Equal(1, report.UnfinishedCount);
        Assert.Equal(3, report.OldestPendingAgeTicks);
        Assert.Null(report.P95AssignToDockTicks);
    }

    [Fact]
    public void Snapshot_limit_drops_whole_decisions_without_limiting_assignments()
    {
        const int count = 448; // 448 + 447 + ... + 1 = 100,576 candidates before the retention cap.
        var jobs = Enumerable.Range(1, count).Select(i => Job($"{i:D3}")).ToArray();
        var run = Collect(jobs, count);
        for (var tick = 1; tick <= count; tick++)
        {
            run.AdvanceReleases(tick);
            Assert.Equal(jobs[tick - 1], run.TryAssignNext("A", "r0c0", tick)?.Assignment.Task);
            run.RecordDockArrival("A", Dock, tick);
            run.CompleteActiveTask("A", tick);
        }

        var report = run.BuildLearningReport(DispatchEtaMode.Collect, null, null);
        Assert.True(report.DroppedDecisions > 0);
        Assert.False(report.CaptureComplete);
        Assert.Null(report.Changed);
        Assert.Null(report.P95ReleaseToDockTicks);
        Assert.Equal(count, report.Observations.Count + report.DroppedDecisions);
        Assert.True(report.Observations.Sum(o => o.Decision.Snapshot.Candidates.Length) <= 100_000);
        Assert.All(report.Observations, o =>
            Assert.Equal(count + 1L - o.Decision.Snapshot.DecisionId, o.Decision.Snapshot.Candidates.Length));
        Assert.Equal(0, report.UnfinishedCount);
    }
}
