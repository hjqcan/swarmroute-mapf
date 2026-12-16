using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SwarmRoute.Dispatch.Application.Contract;
using SwarmRoute.FleetLearning.Application.Contract;
using SwarmRoute.Host.Adapters;
using SwarmRoute.Simulation.Application;

namespace SwarmRoute.Integration.Tests;

public sealed class FleetLearningClosedLoopTests
{
    // Long aisles make a backlog with comparable destinations even with a small fleet.
    private static readonly SimulationRequest Scenario = new(
        Width: 36, Height: 3, AgvCount: 2, Seed: 7,
        ScenarioMode: ScenarioMode.LifelongDispatch, LifelongHorizonTicks: 180);

    private static SimulationService Service(IEtaModelProvider? models = null) =>
        new(new GridFieldFactory(), new FleetLoopDriver(), new InMemorySimulationEngineFactory(),
            NullLogger<SimulationService>.Instance, models);

    // Deliberately favor distant docks to make a shadow decision observable.
    private sealed class FarFirst : IEtaModelProvider, IDispatchEtaEstimator
    {
        public int Loads { get; private set; }
        public string ModelVersion => "far-first";

        public EtaModelLoad Load(EtaScope scope)
        {
            Loads++;
            return new(this);
        }

        public EtaForecast Estimate(EtaBatch batch)
        {
            var max = batch.Candidates.Max(c => c.DistanceWeight!.Value);
            return new(batch.DecisionId, batch.Scope, batch.AsOf, ModelVersion,
                batch.Candidates.ToImmutableDictionary(c => c.Task.TaskId, c => 1 + max - c.DistanceWeight!.Value));
        }
    }

    [Fact]
    public async Task Collect_and_shadow_preserve_baseline_traces_and_observe_real_dock_arrivals()
    {
        var model = new FarFirst();
        var service = Service(model);
        var baseline = await service.RunAsync(Scenario);
        Assert.Null(baseline.FleetLearning);
        Assert.False(JsonSerializer.SerializeToElement(baseline).TryGetProperty("FleetLearning", out _));

        var collect = await service.RunAsync(Scenario with { FleetLearning = DispatchEtaMode.Collect });
        Assert.Equal(0, model.Loads);
        var shadow = await service.RunAsync(Scenario with { FleetLearning = DispatchEtaMode.Shadow });
        Assert.Equal(1, model.Loads);

        var expected = JsonSerializer.Serialize(baseline.Timeline);
        Assert.Equal(expected, JsonSerializer.Serialize(collect.Timeline));
        Assert.Equal(expected, JsonSerializer.Serialize(shadow.Timeline));
        Assert.Equal(baseline.Lifelong, shadow.Lifelong);

        var observed = Assert.IsType<FleetLearningReport>(collect.FleetLearning);
        var report = Assert.IsType<FleetLearningReport>(shadow.FleetLearning);
        Assert.Equal(observed.Scope, report.Scope);
        Assert.Equal(DurationUnit.FleetTick, report.Scope.Unit);
        Assert.Equal(observed.Observations.Select(o => o.Decision.Assignment),
            report.Observations.Select(o => o.Decision.Assignment));
        Assert.Equal(model.ModelVersion, report.ModelVersion);
        Assert.True(report.Disagreements > 0);
        Assert.Equal(0, report.Changed);
        Assert.Equal(report.Opportunities, report.Scored);

        AssertDockLabels(shadow, report);
    }

    private static void AssertDockLabels(SimulationResultDto result, FleetLearningReport report)
    {
        var frames = result.Timeline.Frames.ToDictionary(f => (long)f.Tick);
        Assert.Equal(result.Lifelong!.TasksCompleted, report.Observations.Count(o => o.CompletedTick.HasValue));
        Assert.Contains(report.Observations, o => o.CompletedTick.HasValue);
        foreach (var o in report.Observations)
        {
            if (o.CompletedTick.HasValue)
                Assert.True(o.DockTick < o.CompletedTick);
            if (o.DockTick is long dock)
                Assert.Contains(frames[dock].Positions, p => p.AgentId == o.Decision.Assignment.AgentId &&
                    p.SiteId == o.Decision.Assignment.GoalSiteId && p.Mission == "InService");
        }
    }

    [Fact]
    public async Task Apply_changes_real_assignments_only_within_the_top_business_group()
    {
        var result = await Service(new FarFirst()).RunAsync(Scenario with { FleetLearning = DispatchEtaMode.Apply });
        Assert.Equal(0, result.Stats.Collisions);
        var report = Assert.IsType<FleetLearningReport>(result.FleetLearning);
        Assert.Contains(report.Observations, o => o.DockTick.HasValue &&
            o.Decision.BaselineTaskId != o.Decision.Assignment.Task.TaskId);
        AssertDockLabels(result, report);
        Assert.Equal(report.Disagreements, report.Changed);
        foreach (var o in report.Observations)
        {
            var decision = o.Decision;
            var baseline = Assert.Single(decision.Snapshot.Candidates, c => c.Task.TaskId == decision.BaselineTaskId);
            var selected = decision.Assignment.Task;
            Assert.Equal(decision.SuggestedTaskId, selected.TaskId);
            Assert.Equal(baseline.Task.Priority, selected.Priority);
            Assert.Equal(baseline.Task.DeadlineMs, selected.DeadlineMs);
        }
    }

    [Fact]
    public async Task Apply_without_a_model_falls_back_to_the_unmodified_loop()
    {
        var result = await Service().RunAsync(Scenario with { FleetLearning = DispatchEtaMode.Apply });
        var report = Assert.IsType<FleetLearningReport>(result.FleetLearning);
        Assert.True(report.Fallbacks > 0);
        Assert.Equal(report.Opportunities, report.Fallbacks);
        Assert.Equal(0, report.Changed);
        var baseline = await Service().RunAsync(Scenario);
        Assert.Equal(JsonSerializer.Serialize(baseline.Timeline), JsonSerializer.Serialize(result.Timeline));
    }
}
