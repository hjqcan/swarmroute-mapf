using SwarmRoute.Dispatch.Application.Contract;

namespace SwarmRoute.FleetLearning.Application.Contract;

/// <summary>One effective assignment. A null dock tick is right-censored, never a zero-duration label.</summary>
public sealed record DispatchObservation(EtaDecision Decision, long? DockTick, long? CompletedTick);

/// <summary>One discrete run. Task and decision identifiers are local to this report.
/// OldestPendingAgeTicks measures released but unassigned work at the horizon.</summary>
public sealed record FleetLearningReport(
    EtaScope Scope, DispatchEtaMode Mode, string? ModelVersion, string? ModelIssue,
    long HorizonTicks, int UnfinishedCount, long OldestPendingAgeTicks,
    int DroppedDecisions, IReadOnlyList<DispatchObservation> Observations)
{
    // A truncated capture must never masquerade as an unbiased run summary.
    public bool CaptureComplete => DroppedDecisions == 0;
    public int? Opportunities => CaptureComplete ? Observations.Count(o => o.Decision.HasOpportunity) : null;
    public int? Scored => CaptureComplete ? Observations.Count(o => o.Decision.Forecast is not null) : null;
    public int? Fallbacks => CaptureComplete ? Observations.Count(o => o.Decision.FallbackReason is not null) : null;
    public int? Disagreements => CaptureComplete ? Observations.Count(o => o.Decision.SuggestedTaskId != o.Decision.BaselineTaskId) : null;
    public int? Changed => CaptureComplete ? Observations.Count(o => o.Decision.Assignment.Task.TaskId != o.Decision.BaselineTaskId) : null;
    public int? Censored => CaptureComplete ? Observations.Count(o => o.DockTick is null) : null;
    public long? P95AssignToDockTicks => P95(o => o.Decision.Snapshot.AsOf);
    public long? P95ReleaseToDockTicks => P95(o => o.Decision.Assignment.Task.ReleaseMs);

    private long? P95(Func<DispatchObservation, long> start)
    {
        if (!CaptureComplete)
            return null;
        var times = Observations.Where(o => o.DockTick.HasValue)
            .Select(o => o.DockTick!.Value - start(o)).Order().ToArray();
        return times.Length == 0 ? null : times[(int)Math.Ceiling(0.95 * times.Length) - 1];
    }
}

/// <summary>Resolve once per run. A missing or rejected artifact leaves the baseline in control.</summary>
public interface IEtaModelProvider
{
    EtaModelLoad Load(EtaScope scope);
}

public sealed record EtaModelLoad(IDispatchEtaEstimator? Estimator, string? Issue = null);
