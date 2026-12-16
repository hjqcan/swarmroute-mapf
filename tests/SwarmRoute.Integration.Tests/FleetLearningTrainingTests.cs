using System.Text.Json;
using System.Text.Json.Serialization;
using SwarmRoute.Dispatch.Application.Contract;
using SwarmRoute.Dispatch.Domain;
using SwarmRoute.FleetLearning.Application;
using SwarmRoute.FleetLearning.Application.Contract;

namespace SwarmRoute.Integration.Tests;

public sealed class FleetLearningTrainingTests
{
    private static readonly EtaScope Scope = new(DockEta.Source, "grid-lab", "layout", DockEta.FeatureVersion,
        DurationUnit.FleetTick);

    private static DispatchObservation Row(int id, long at, long? dock, int inbound = 0)
    {
        var task = new TransportTask($"job-{id}", "dock", 1, 0, null);
        var other = new TransportTask($"other-{id}", "other", 1, 0, null);
        var batch = new EtaBatch(id, Scope, at, $"agent-{id}", "start",
            [new(other, 9000, 1, 0), new(task, 1000, 1, inbound)]);
        var choice = new EtaDecision(batch, task.TaskId, other.TaskId, new(batch.AgentId, task), true, null, null);
        return new(choice, dock, dock + 5);
    }

    private static FleetLearningReport Capture() => new(Scope, DispatchEtaMode.Shadow, null, null, 100, 1, 0, 0,
    [
        Row(1, 1, 3), Row(2, 4, 6), Row(3, 10, 12), Row(4, 15, 25, 1), Row(5, 28, 38, 1),
        Row(6, 40, 50, 1), Row(7, 45, 70), Row(8, 55, 57), Row(9, 65, 75, 1), Row(10, 95, null)
    ]);

    [Theory]
    [InlineData(EtaModelKind.Median)]
    [InlineData(EtaModelKind.Regression)]
    public void Labels_use_only_chosen_task_and_dock_by_cutoff_without_holdout_leakage(EtaModelKind kind)
    {
        var capture = Capture();
        var result = EtaTrainer.Train(capture, 50, kind);
        var e = result.Evaluation;
        Assert.Equal((6, 1, 1, 2), (e.Training, e.CrossingCutoff, e.Censored, e.Holdout));
        Assert.Equal(2, e.Median.Count);
        Assert.Equal(4d, e.Median.MeanAbsoluteTicks);
        Assert.True(e.Regression.MeanAbsoluteTicks < e.Median.MeanAbsoluteTicks);
        if (kind == EtaModelKind.Median)
        {
            Assert.Equal(new RouteMedian("start", "dock", 6), Assert.Single(result.Model.Routes));
            Assert.Equal(new DistanceMedian(1000, 6), Assert.Single(result.Model.Distances));
        }

        // Completion (even on the cutoff row), crossing and future labels cannot enter the fitted parameters.
        var changed = capture.Observations.ToArray();
        changed[5] = changed[5] with { CompletedTick = 92 };
        changed[6] = Row(7, 45, 90);
        changed[7] = Row(8, 55, 92);
        var second = EtaTrainer.Train(capture with { Observations = changed }, 50, kind);
        Assert.Equal(result.Model.ComputeVersion(), second.Model.ComputeVersion());
        Assert.NotEqual(e, second.Evaluation);
    }

    [Theory]
    [InlineData(EtaModelKind.Median)]
    [InlineData(EtaModelKind.Regression)]
    public void Capture_and_model_roundtrip_check_version_scope_coverage_and_corruption(EtaModelKind kind)
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() }, RespectRequiredConstructorParameters = true
        };
        var capture = JsonSerializer.Deserialize<FleetLearningReport>(JsonSerializer.Serialize(Capture(), json), json)!;
        var model = EtaTrainer.Train(capture, 50, kind).Model;
        var path = Path.GetTempFileName();
        try
        {
            using (var stream = File.Create(path))
                model.Save(stream);
            var provider = new JsonEtaModelProvider(path);
            var estimator = Assert.IsAssignableFrom<IDispatchEtaEstimator>(provider.Load(Scope).Estimator);
            Assert.Equal(model.ComputeVersion(), estimator.ModelVersion);
            var batch = capture.Observations[0].Decision.Snapshot;
            Assert.Null(estimator.Estimate(batch)); // One unobserved distance rejects the whole batch.
            var known = batch with { Candidates = [batch.Candidates[1]] };
            var forecast = Assert.IsType<EtaForecast>(estimator.Estimate(known));
            Assert.Equal(batch.DecisionId, forecast.DecisionId);
            Assert.Equal("job-1", Assert.Single(forecast.DurationByTask).Key);
            Assert.Null(estimator.Estimate(known with { Scope = Scope with { SiteId = "other" } }));
            Assert.Equal("scope-mismatch", provider.Load(Scope with { MapVersion = "another" }).Issue);
            Assert.Null(provider.Load(Scope with { Unit = DurationUnit.Millisecond }).Estimator);
            File.WriteAllText(path, File.ReadAllText(path).Replace(model.ComputeVersion(), "changed"));
            Assert.Equal("invalid-model", provider.Load(Scope).Issue);
            File.WriteAllText(path, "{");
            Assert.Null(provider.Load(Scope).Estimator);
            Assert.NotNull(estimator.Estimate(known)); // A running simulation retains its pinned model.
        }
        finally
        {
            File.Delete(path);
        }
        Assert.Null(new JsonEtaModelProvider(path).Load(Scope).Estimator);
    }

    [Fact]
    public void Incomplete_or_misaligned_captures_cannot_be_fitted()
    {
        var capture = Capture();
        void Reject(FleetLearningReport r) =>
            Assert.Throws<InvalidDataException>(() => EtaTrainer.Train(r, 50, EtaModelKind.Regression));
        Reject(capture with { DroppedDecisions = 1 });
        Reject(capture with { Scope = Scope with { Unit = DurationUnit.Millisecond } });
        Reject(capture with { Scope = Scope with { MapVersion = "another" } });
        Reject(capture with { Observations = [.. capture.Observations, capture.Observations[0]] });
        Reject(capture with { Observations = [.. capture.Observations, Row(11, 99, 98)] });
        Reject(capture with { Observations = [.. capture.Observations, Row(11, 99, null) with { CompletedTick = 100 }] });
        Assert.Throws<InvalidDataException>(() => EtaTrainer.Train(capture, 99, EtaModelKind.Median));
    }
}
