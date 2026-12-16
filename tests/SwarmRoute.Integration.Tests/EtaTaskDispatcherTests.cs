using System.Collections.Immutable;
using SwarmRoute.Dispatch.Application;
using SwarmRoute.Dispatch.Application.Contract;
using SwarmRoute.Dispatch.Domain;
using SwarmRoute.Simulation.Application;

namespace SwarmRoute.Integration.Tests;

public sealed class EtaTaskDispatcherTests
{
    private static readonly EtaScope Scope = new("simulation", "site", "map", "features", DurationUnit.FleetTick);
    private static readonly TransportTask Near = new("near", "r0c1", 2, 0, 20);
    private static readonly TransportTask Far = new("far", "r0c3", 2, 10, 20);

    private sealed class Estimator(Func<EtaBatch, EtaForecast?> score) : IDispatchEtaEstimator
    {
        public string ModelVersion => "v1";
        public List<EtaBatch> Calls { get; } = [];

        public EtaForecast? Estimate(EtaBatch batch)
        {
            Calls.Add(batch);
            return score(batch);
        }
    }

    private static EtaForecast Forecast(EtaBatch batch) =>
        new(batch.DecisionId, batch.Scope, batch.AsOf, "v1",
            batch.Candidates.ToImmutableDictionary(c => c.Task.TaskId, c => c.Task == Near ? 9L : 4L));

    private static EtaDecision? Decide(
        Estimator? estimator, DispatchEtaMode mode = DispatchEtaMode.Apply,
        long minimum = 0, TransportTask[]? tasks = null) =>
        new EtaTaskDispatcher(mode, estimator, minimum).Decide(
            7, Scope, "agv", "r0c0", tasks ?? [Near, Far], new GridFieldFactory().BuildGrid(4, 1).Graph,
            10, new Dictionary<string, int> { ["r0c1"] = 2 });

    [Fact]
    public void Snapshot_includes_the_released_backlog_but_only_reachable_business_ties_are_scored()
    {
        var estimator = new Estimator(Forecast);
        var decision = Decide(estimator, tasks:
        [
            Far, Near,
            new("later", "r0c1", 2, 0, 21),
            new("no-deadline", "r0c2", 2, 0, null),
            new("lower", "r0c0", 1, 0, 10),
            new("future", "r0c1", 3, 11, 12),
            new("unknown", "missing", 2, 0, 20)
        ])!;

        var batch = Assert.Single(estimator.Calls);
        Assert.Equal(new[] { "far", "near" }, batch.Candidates.Select(c => c.Task.TaskId));
        Assert.Equal(new EtaCandidate(Near, 1000, 2, 2), batch.Candidates[1]);
        Assert.Equal(new EtaCandidate(Far, 3000, 1, 0), batch.Candidates[0]);
        Assert.Equal(6, decision.Snapshot.Candidates.Length);
        Assert.DoesNotContain(decision.Snapshot.Candidates, c => c.Task.TaskId == "future");
        Assert.Null(decision.Snapshot.Candidates.Single(c => c.Task.TaskId == "unknown").DistanceWeight);
        Assert.True(decision.HasOpportunity);
        Assert.Equal("near", decision.BaselineTaskId);
        Assert.Equal("far", decision.SuggestedTaskId);
        Assert.Equal(Far, decision.Assignment.Task);
        Assert.Null(decision.FallbackReason);
    }

    [Theory]
    [InlineData(DispatchEtaMode.Off, 0, "near", "near", 0)]
    [InlineData(DispatchEtaMode.Collect, 0, "near", "near", 0)]
    [InlineData(DispatchEtaMode.Shadow, 0, "far", "near", 1)]
    [InlineData(DispatchEtaMode.Apply, 5, "far", "far", 1)]
    [InlineData(DispatchEtaMode.Apply, 6, "near", "near", 1)]
    public void Only_apply_can_adopt_a_sufficient_improvement(
        DispatchEtaMode mode, long minimum, string suggested, string chosen, int calls)
    {
        var estimator = new Estimator(Forecast);
        var decision = Decide(estimator, mode, minimum)!;
        Assert.Equal(calls, estimator.Calls.Count);
        Assert.Equal(suggested, decision.SuggestedTaskId);
        Assert.Equal(chosen, decision.Assignment.Task.TaskId);
        Assert.Equal(calls == 1, decision.Forecast != null);
    }

    [Fact]
    public void No_distinct_reachable_choice_never_calls_the_estimator_and_preserves_legacy_fallback()
    {
        var estimator = new Estimator(Forecast);
        Assert.Null(Decide(estimator, tasks: [new("future", "r0c1", 1, 11, null)]));
        var sameDock = Decide(estimator, tasks: [Near, new("second", Near.GoalSiteId, 2, 0, 20)])!;
        Assert.False(sameDock.HasOpportunity);
        Assert.Equal(Near, sameDock.Assignment.Task);
        var unreachable = Decide(estimator, tasks: [new("only", "unknown", 2, 0, null)])!;
        Assert.Equal("only", unreachable.Assignment.Task.TaskId);
        Assert.False(unreachable.HasOpportunity);
        Assert.Empty(estimator.Calls);
    }

    [Fact]
    public void Equal_estimates_fall_back_to_distance_then_ordinal_id_regardless_of_input_order()
    {
        var other = new TransportTask("A", "r0c1", 2, 0, 20);
        var estimator = new Estimator(b => Forecast(b) with
        {
            DurationByTask = b.Candidates.ToImmutableDictionary(c => c.Task.TaskId, _ => 5L)
        });
        Assert.Equal(other, Decide(estimator, tasks: [Far, Near, other])!.Assignment.Task);
        Assert.Equal(other, Decide(estimator, tasks: [other, Near, Far])!.Assignment.Task);
        Assert.Equal(2, estimator.Calls.Count);
    }

    [Theory]
    [InlineData("missing-model", "model-unavailable")]
    [InlineData("null", "outside-coverage")]
    [InlineData("throw", "estimator-error")]
    [InlineData("decision")]
    [InlineData("clock")]
    [InlineData("map")]
    [InlineData("unit")]
    [InlineData("features")]
    [InlineData("version")]
    [InlineData("partial")]
    [InlineData("substitution")]
    [InlineData("negative")]
    public void Unusable_estimate_is_rejected_for_the_whole_group(string fault, string reason = "invalid-forecast")
    {
        var estimator = new Estimator(batch =>
        {
            var f = Forecast(batch);
            return fault switch
            {
                "null" => null,
                "throw" => throw new InvalidOperationException(),
                "decision" => f with { DecisionId = 8 },
                "clock" => f with { AsOf = 9 },
                "map" => f with { Scope = Scope with { MapVersion = "another" } },
                "unit" => f with { Scope = Scope with { Unit = DurationUnit.Millisecond } },
                "features" => f with { Scope = Scope with { FeatureVersion = "stale" } },
                "version" => f with { ModelVersion = "v2" },
                "partial" => f with { DurationByTask = f.DurationByTask.Remove("near") },
                "substitution" => f with { DurationByTask = f.DurationByTask.Remove("far").Add("other", 0) },
                "negative" => f with { DurationByTask = f.DurationByTask.SetItem("far", -1) },
                _ => f
            };
        });
        var result = Decide(fault == "missing-model" ? null : estimator)!;
        Assert.Equal(reason, result.FallbackReason);
        Assert.Equal(Near, result.Assignment.Task);
        Assert.Equal(result.BaselineTaskId, result.SuggestedTaskId);
        Assert.Null(result.Forecast);
    }
}
