using SwarmRoute.Dispatch.Application;
using SwarmRoute.Dispatch.Application.Contract;
using SwarmRoute.FleetLearning.Application.Contract;

namespace SwarmRoute.Simulation.Application;

public sealed partial class LifelongRuntime
{
    private readonly LearningRun? _learning;

    private sealed class LearningRun(EtaTaskDispatcher dispatcher, EtaScope scope)
    {
        private int _remainingCandidates = 100_000;
        public EtaTaskDispatcher Dispatcher { get; } = dispatcher;
        public EtaScope Scope { get; } = scope;
        public long ObservedThrough { get; set; }
        public List<EtaDecision> Decisions { get; } = [];
        public int Dropped { get; private set; }

        public void Record(EtaDecision decision)
        {
            // Cap retained snapshots, never the group the dispatcher can consider.
            if (decision.Snapshot.Candidates.Length > _remainingCandidates)
            {
                Dropped++;
                return;
            }

            _remainingCandidates -= decision.Snapshot.Candidates.Length;
            Decisions.Add(decision);
        }
    }

    private EtaDecision? Decide(LearningRun run, string agentId, string currentSiteId, long nowTick)
    {
        // Read the live ledger again for each vehicle. An earlier assignment in this tick already counts,
        // even if its snapshot was dropped. Vehicles in service or clearing to parking no longer count.
        var inbound = _activeTaskByAgent.Values.Select(id => _ledger[id])
            .Where(record => record.DockTick is null)
            .CountBy(record => record.GoalSiteId, StringComparer.Ordinal)
            .ToDictionary(StringComparer.Ordinal);

        return run.Dispatcher.Decide(run.Decisions.Count + run.Dropped + 1L, run.Scope,
            agentId, currentSiteId, _backlog, _graph, nowTick, inbound);
    }

    /// <summary>Capture the first service entry at the assigned dock, independently of the parking pass.</summary>
    public void RecordDockArrival(string agentId, string dock, long nowTick)
    {
        if (_learning is null || !_activeTaskByAgent.TryGetValue(agentId, out var taskId))
            return;

        var record = _ledger[taskId];
        if (record.GoalSiteId == dock && record.AssignTick <= nowTick)
            record.DockTick ??= nowTick;
    }

    /// <summary>Freeze effective assignments and their outcomes at the final observed tick, including early stops.</summary>
    public FleetLearningReport BuildLearningReport(DispatchEtaMode mode, string? modelVersion, string? modelIssue)
    {
        var run = _learning ?? throw new InvalidOperationException("ETA capture is disabled for this run.");
        var observations = run.Decisions.Select(decision =>
        {
            var record = _ledger[decision.Assignment.Task.TaskId];
            return new DispatchObservation(decision, record.DockTick, record.CompleteTick);
        }).ToArray();

        return new FleetLearningReport(run.Scope, mode, modelVersion, modelIssue, run.ObservedThrough,
            UnfinishedCount: _backlog.Count + _activeTaskByAgent.Count,
            OldestPendingAgeTicks: _backlog.Count == 0 ? 0 : run.ObservedThrough - _backlog.Min(task => task.ReleaseMs),
            DroppedDecisions: run.Dropped, Observations: observations);
    }
}
