using SwarmRoute.Dispatch.Application.Contract;
using SwarmRoute.FleetLearning.Application.Contract;

namespace SwarmRoute.FleetLearning.Application;

public sealed record EtaError(int Count, double? MeanAbsoluteTicks, long? P95AbsoluteTicks);

/// <summary>Compare errors only on held-out assignments covered by both estimators.</summary>
public sealed record EtaEvaluation(int Training, int CrossingCutoff, int Censored, int Holdout,
    int MedianCovered, int RegressionCovered, EtaError Median, EtaError Regression);

public sealed record EtaTrainingResult(EtaModel Model, EtaEvaluation Evaluation);

/// <summary>Offline fitting on one continuous clock. Never pool reset simulation clocks.</summary>
public static class EtaTrainer
{
    private sealed record Sample(string From, EtaCandidate Candidate, long Assigned, long Dock)
    {
        public long Duration => Dock - Assigned;
        public long Distance => Candidate.DistanceWeight!.Value;
    }

    public static EtaTrainingResult Train(FleetLearningReport report, long cutoffTick, EtaModelKind kind)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (!DockEta.Supports(report.Scope) || report.DroppedDecisions != 0 || report.Observations is null)
            throw new InvalidDataException("A complete lifelong-discrete capture with the current schema is required.");
        if (cutoffTick <= 0 || cutoffTick >= report.HorizonTicks)
            throw new ArgumentOutOfRangeException(nameof(cutoffTick), "Choose a tick inside the observed horizon.");

        var samples = Project(report).ToArray();
        // An assignment before the cutoff whose outcome arrives later belongs to neither partition.
        var train = samples.Where(s => s.Dock <= cutoffTick).ToArray();
        var holdout = samples.Where(s => s.Assigned > cutoffTick).ToArray();
        if (train.Length < 4 || holdout.Length == 0)
            throw new InvalidDataException("Need at least four training labels and one later holdout label.");

        var medianModel = new EtaModel(report.Scope, EtaModelKind.Median, cutoffTick, train.Length,
            train.GroupBy(s => (s.From, s.Candidate.Task.GoalSiteId)).Where(g => g.Count() >= 3)
                .Select(g => new RouteMedian(g.Key.From, g.Key.GoalSiteId, Median(g))).ToArray(),
            train.GroupBy(s => s.Distance).Select(g => new DistanceMedian(g.Key, Median(g))).ToArray(), null);
        var regressionModel = new EtaModel(report.Scope, EtaModelKind.Regression, cutoffTick, train.Length,
            [], [], FitRegression(train));
        var median = new EtaEstimator(medianModel);
        var regression = new EtaEstimator(regressionModel);
        var predictions = holdout.Select(s => (
            s.Duration, M: median.Predict(s.From, s.Candidate), R: regression.Predict(s.From, s.Candidate))).ToArray();
        var common = predictions.Where(p => p.M.HasValue && p.R.HasValue).ToArray();
        var metrics = new EtaEvaluation(train.Length, samples.Length - train.Length - holdout.Length,
            report.Observations.Count - samples.Length, holdout.Length, predictions.Count(p => p.M.HasValue), predictions.Count(p => p.R.HasValue),
            Error(common.Select(p => Math.Abs(p.M!.Value - p.Duration))),
            Error(common.Select(p => Math.Abs(p.R!.Value - p.Duration))));
        return new(kind == EtaModelKind.Median ? medianModel : regressionModel, metrics);
    }

    private static IEnumerable<Sample> Project(FleetLearningReport report)
    {
        var assignedTasks = new HashSet<string>(StringComparer.Ordinal);
        long previous = 0;
        foreach (var observation in report.Observations)
        {
            if (observation?.Decision is not { Snapshot: { } snapshot, Assignment: { } assigned } ||
                snapshot.Scope != report.Scope || snapshot.DecisionId != assignedTasks.Count + 1L ||
                snapshot.AsOf < previous || snapshot.AsOf > report.HorizonTicks ||
                string.IsNullOrWhiteSpace(snapshot.FromSiteId) || assigned.AgentId != snapshot.AgentId ||
                !assignedTasks.Add(assigned.Task.TaskId) || snapshot.Candidates.IsDefaultOrEmpty)
                throw new InvalidDataException("Inconsistent scope, assignment, clock or decision sequence.");
            previous = snapshot.AsOf;

            // Only the executed task has a label, including when a shadow forecast preferred another task.
            var matches = snapshot.Candidates.Where(c => c?.Task?.TaskId == assigned.Task.TaskId).ToArray();
            if (matches.Length != 1 || matches[0].Task != assigned.Task || assigned.Task.ReleaseMs > snapshot.AsOf ||
                matches[0] is not { DistanceWeight: >= 0, QueueLength: >= 1, InboundCount: >= 0 })
                throw new InvalidDataException("The selected candidate is missing, duplicated or invalid.");

            if (observation.DockTick is not long dock)
            {
                if (observation.CompletedTick.HasValue)
                    throw new InvalidDataException("Completion without a dock arrival.");
                continue;
            }
            if (dock < snapshot.AsOf || dock > report.HorizonTicks ||
                observation.CompletedTick < dock || observation.CompletedTick > report.HorizonTicks)
                throw new InvalidDataException("Invalid dock or completion time.");
            yield return new Sample(snapshot.FromSiteId, matches[0], snapshot.AsOf, dock);
        }
    }

    private static long Median(IEnumerable<Sample> group)
    {
        var v = group.Select(s => s.Duration).Order().ToArray();
        var low = v[(v.Length - 1) / 2];
        return low + (v[v.Length / 2] - low) / 2;
    }

    private static EtaError Error(IEnumerable<long> errors)
    {
        var sorted = errors.Order().ToArray();
        return sorted.Length == 0 ? new(0, null, null)
            : new(sorted.Length, sorted.Average(), sorted[(int)Math.Ceiling(0.95 * sorted.Length) - 1]);
    }

    // Ridge regression on centered, standardized columns. Coordinate descent avoids a matrix dependency.
    // The intercept is unpenalized. A column constant throughout training contributes no slope.
    private static EtaRegression FitRegression(Sample[] rows)
    {
        double[][] columns =
        [
            rows.Select(s => (double)s.Distance).ToArray(),
            rows.Select(s => (double)s.Candidate.QueueLength).ToArray(),
            rows.Select(s => (double)s.Candidate.InboundCount).ToArray()
        ];
        double mean = rows.Average(s => s.Duration);
        var residual = rows.Select(s => s.Duration - mean).ToArray();
        var centers = columns.Select(x => x.Average()).ToArray();
        var scales = new double[columns.Length];
        var weights = new double[columns.Length];
        for (int j = 0; j < columns.Length; ++j)
        {
            var x = columns[j];
            scales[j] = Math.Sqrt(x.Average(v => Math.Pow(v - centers[j], 2)));
            if (scales[j] == 0)
                scales[j] = 1;
            for (int i = 0; i < x.Length; ++i)
                x[i] = (x[i] - centers[j]) / scales[j];
        }

        const double penalty = 1;
        for (int pass = 0; pass < 100; ++pass)
        {
            double change = 0;
            for (int j = 0; j < columns.Length; ++j)
            {
                var x = columns[j];
                double numerator = 0, denominator = penalty;
                for (int i = 0; i < x.Length; ++i)
                {
                    numerator += x[i] * (residual[i] + weights[j] * x[i]);
                    denominator += x[i] * x[i];
                }
                var delta = numerator / denominator - weights[j];
                weights[j] += delta;
                change = Math.Max(change, Math.Abs(delta));
                for (int i = 0; i < x.Length; ++i)
                    residual[i] -= delta * x[i];
            }
            if (change < 1e-9)
                break;
        }

        for (int j = 0; j < columns.Length; ++j)
        {
            weights[j] /= scales[j];
            mean -= weights[j] * centers[j];
        }
        return new EtaRegression(mean, weights[0], weights[1], weights[2],
            rows.Min(s => s.Distance), rows.Max(s => s.Distance),
            rows.Min(s => s.Candidate.QueueLength), rows.Max(s => s.Candidate.QueueLength),
            rows.Min(s => s.Candidate.InboundCount), rows.Max(s => s.Candidate.InboundCount));
    }
}
