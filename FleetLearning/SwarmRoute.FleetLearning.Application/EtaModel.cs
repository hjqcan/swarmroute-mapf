using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using SwarmRoute.Dispatch.Application.Contract;
using SwarmRoute.FleetLearning.Application.Contract;

namespace SwarmRoute.FleetLearning.Application;

[JsonConverter(typeof(JsonStringEnumConverter<EtaModelKind>))]
public enum EtaModelKind { Median, Regression }

public sealed record RouteMedian(string From, string To, long Ticks);
public sealed record DistanceMedian(long Weight, long Ticks);
public sealed record EtaRegression(double Intercept, double Distance, double Queue, double Inbound,
    long MinDistance, long MaxDistance, int MinQueue, int MaxQueue, int MinInbound, int MaxInbound)
{
    internal long? Predict(EtaCandidate candidate)
    {
        if (candidate.DistanceWeight is not long d || d < MinDistance || d > MaxDistance ||
            candidate.QueueLength < MinQueue || candidate.QueueLength > MaxQueue ||
            candidate.InboundCount < MinInbound || candidate.InboundCount > MaxInbound)
            return null;

        var ticks = Intercept + Distance * d + Queue * candidate.QueueLength + Inbound * candidate.InboundCount;
        return ticks is >= 0 and <= int.MaxValue ? (long)Math.Round(ticks, MidpointRounding.AwayFromZero) : null;
    }
}

/// <summary>Data only. ModelVersion fingerprints the canonical parameters, including scope and training cutoff.</summary>
public sealed record EtaModel(EtaScope Scope, EtaModelKind Kind, long CutoffTick, int TrainingCount,
    RouteMedian[] Routes, DistanceMedian[] Distances, EtaRegression? Regression)
{
    public string ComputeVersion() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));

    public void Save(Stream output) =>
        JsonSerializer.Serialize(output, new Artifact(ComputeVersion(), this));

    internal sealed record Artifact(string ModelVersion, EtaModel Model);
}

/// <summary>Immutable indexes for one run. A single uncovered candidate invalidates the batch.</summary>
internal sealed class EtaEstimator : IDispatchEtaEstimator
{
    private readonly EtaScope _scope;
    private readonly FrozenDictionary<(string From, string To), long> _routes;
    private readonly FrozenDictionary<long, long> _distances;
    private readonly EtaRegression? _regression;

    public string ModelVersion { get; }

    internal EtaEstimator(EtaModel model)
    {
        if (!DockEta.Supports(model.Scope) || model.CutoffTick <= 0 || model.TrainingCount < 1 ||
            model.Routes is null || model.Distances is null ||
            model.Routes.Any(r => r is null || string.IsNullOrWhiteSpace(r.From) || string.IsNullOrWhiteSpace(r.To)
                || r.Ticks < 0 || r.Ticks > model.CutoffTick) ||
            model.Distances.Any(d => d is null || d.Weight < 0 || d.Ticks < 0 || d.Ticks > model.CutoffTick))
            throw new InvalidDataException("Invalid ETA scope or history.");

        var valid = model.Kind switch
        {
            EtaModelKind.Median => model.Regression is null && model.Distances.Length > 0,
            EtaModelKind.Regression => model.Routes.Length == 0 && model.Distances.Length == 0 &&
                model.Regression is { MinDistance: >= 0, MinQueue: >= 1, MinInbound: >= 0 } r &&
                r.MaxDistance >= r.MinDistance && r.MaxQueue >= r.MinQueue && r.MaxInbound >= r.MinInbound &&
                double.IsFinite(r.Intercept) && double.IsFinite(r.Distance) &&
                double.IsFinite(r.Queue) && double.IsFinite(r.Inbound),
            _ => false
        };
        if (!valid)
            throw new InvalidDataException("Invalid ETA parameters.");

        _scope = model.Scope;
        ModelVersion = model.ComputeVersion();
        _regression = model.Regression;
        _routes = model.Routes.ToFrozenDictionary(r => (r.From, r.To), r => r.Ticks);
        _distances = model.Distances.ToFrozenDictionary(d => d.Weight, d => d.Ticks);
    }

    internal long? Predict(string from, EtaCandidate candidate)
    {
        if (candidate.DistanceWeight is not long weight || weight < 0 ||
            candidate.QueueLength < 1 || candidate.InboundCount < 0)
            return null;
        if (_regression is not null)
            return _regression.Predict(candidate);
        if (_routes.TryGetValue((from, candidate.Task.GoalSiteId), out var ticks))
            return ticks;
        return _distances.TryGetValue(weight, out ticks) ? ticks : null;
    }

    public EtaForecast? Estimate(EtaBatch batch)
    {
        if (batch.Scope != _scope || batch.Candidates.IsDefaultOrEmpty)
            return null;

        var durations = ImmutableDictionary.CreateBuilder<string, long>(StringComparer.Ordinal);
        foreach (var candidate in batch.Candidates)
        {
            if (Predict(batch.FromSiteId, candidate) is not long ticks)
                return null;
            durations.Add(candidate.Task.TaskId, ticks);
        }
        return new EtaForecast(batch.DecisionId, batch.Scope, batch.AsOf, ModelVersion, durations.ToImmutable());
    }
}
