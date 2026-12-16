using System.Collections.Immutable;
using SwarmRoute.Dispatch.Application.Contract;
using SwarmRoute.Dispatch.Domain;
using SwarmRoute.Map.Domain.ValueObjects;

namespace SwarmRoute.Dispatch.Application;

/// <summary>
/// A run-local policy over the existing priority dispatcher. ETA can only reorder reachable tasks
/// tied with the baseline on both business keys. The estimator never sees the mutable backlog.
/// </summary>
public sealed class EtaTaskDispatcher
{
    private readonly DispatchEtaMode _mode;
    private readonly IDispatchEtaEstimator? _estimator;
    private readonly long _minimumImprovementTicks;

    public EtaTaskDispatcher(DispatchEtaMode mode, IDispatchEtaEstimator? estimator, long minimumImprovementTicks = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumImprovementTicks);
        _mode = mode;
        _estimator = estimator;
        _minimumImprovementTicks = minimumImprovementTicks;
    }

    public EtaDecision? Decide(
        long decisionId, EtaScope scope, string agentId, string currentSiteId,
        IReadOnlyList<TransportTask> pending, RoadmapGraph roadmap, long nowTick,
        IReadOnlyDictionary<string, int> inboundByDock)
    {
        var distances = new Dictionary<string, long?>(StringComparer.Ordinal);
        var baseline = PriorityTaskDispatcher.Select(agentId, currentSiteId, pending, roadmap, nowTick, distances);
        if (baseline is null)
            return null;

        // Compute distance and queue size once per distinct dock, including tasks outside the scoring group.
        var candidates = pending.Where(t => t.ReleaseMs <= nowTick)
            .GroupBy(t => t.GoalSiteId, StringComparer.Ordinal)
            .SelectMany(queue =>
            {
                var distance = distances[queue.Key];
                var inbound = inboundByDock.GetValueOrDefault(queue.Key);
                var count = queue.Count();
                return queue.Select(t => new EtaCandidate(t, distance, count, inbound));
            })
            .OrderBy(c => c.Task.TaskId, StringComparer.Ordinal)
            .ToImmutableArray();

        var snapshot = new EtaBatch(decisionId, scope, nowTick, agentId, currentSiteId, candidates);
        var first = baseline.Task;
        var group = candidates.Where(c => c.DistanceWeight.HasValue &&
            c.Task.Priority == first.Priority && c.Task.DeadlineMs == first.DeadlineMs).ToImmutableArray();
        var opportunity = group.Any(c => c.Task.GoalSiteId != first.GoalSiteId) &&
                          group.Any(c => c.Task.TaskId == first.TaskId);

        EtaDecision KeepBaseline(string? reason = null) =>
            new(snapshot, first.TaskId, first.TaskId, baseline, opportunity, null, reason);

        if (!opportunity || _mode is not (DispatchEtaMode.Shadow or DispatchEtaMode.Apply))
            return KeepBaseline();
        if (_estimator is null)
            return KeepBaseline("model-unavailable");

        EtaForecast? forecast;
        string version;
        try
        {
            version = _estimator.ModelVersion;
            forecast = _estimator.Estimate(snapshot with { Candidates = group });
        }
        catch (Exception)
        {
            // An optional estimator failure must not stop task assignment.
            return KeepBaseline("estimator-error");
        }

        if (forecast is null)
            return KeepBaseline("outside-coverage");
        if (forecast.DecisionId != decisionId || forecast.Scope != scope || forecast.AsOf != nowTick ||
            string.IsNullOrWhiteSpace(version) || forecast.ModelVersion != version ||
            forecast.DurationByTask is not { } eta || eta.Count != group.Length ||
            eta.Values.Any(duration => duration < 0) ||
            !eta.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(group.Select(c => c.Task.TaskId)))
            return KeepBaseline("invalid-forecast");

        var best = group.OrderBy(c => eta[c.Task.TaskId])
            .ThenBy(c => c.DistanceWeight)
            .ThenBy(c => c.Task.TaskId, StringComparer.Ordinal)
            .First().Task;
        var gain = eta[first.TaskId] - eta[best.TaskId];
        var suggested = gain >= _minimumImprovementTicks ? best : first;
        var assignment = _mode == DispatchEtaMode.Apply ? new TaskAssignment(agentId, suggested) : baseline;
        return new EtaDecision(snapshot, first.TaskId, suggested.TaskId, assignment, opportunity, forecast, null);
    }
}
