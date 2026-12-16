using System.Collections.Immutable;
using SwarmRoute.Dispatch.Domain;

namespace SwarmRoute.Dispatch.Application.Contract;

/// <summary>Off preserves the existing dispatcher. Shadow scores without changing its choice.</summary>
public enum DispatchEtaMode { Off, Collect, Shadow, Apply }

public enum DurationUnit { FleetTick, Millisecond }

/// <summary>Models for different clocks, topologies or feature definitions are not interchangeable.</summary>
public sealed record EtaScope(
    string Source, string SiteId, string MapVersion, string FeatureVersion, DurationUnit Unit);

/// <summary>QueueLength includes this task and other pending tasks for the same dock.
/// InboundCount counts assigned vehicles yet to reach that dock. Null distance denotes an unreachable goal.</summary>
public sealed record EtaCandidate(TransportTask Task, long? DistanceWeight, int QueueLength, int InboundCount);

/// <summary>DecisionId is unique within one run. AsOf and durations share the scope's clock.</summary>
public sealed record EtaBatch(
    long DecisionId, EtaScope Scope, long AsOf, string AgentId, string FromSiteId,
    ImmutableArray<EtaCandidate> Candidates);

public sealed record EtaForecast(
    long DecisionId, EtaScope Scope, long AsOf, string ModelVersion,
    ImmutableDictionary<string, long> DurationByTask);

/// <summary>Local, synchronous and read-only. No I/O or training inside a decision.
/// Return null if any candidate is outside the model's coverage.</summary>
public interface IDispatchEtaEstimator
{
    string ModelVersion { get; }
    EtaForecast? Estimate(EtaBatch batch);
}

/// <summary>Snapshot contains the entire released backlog. Forecast covers the comparable group only.</summary>
public sealed record EtaDecision(
    EtaBatch Snapshot, string BaselineTaskId, string SuggestedTaskId, TaskAssignment Assignment,
    bool HasOpportunity, EtaForecast? Forecast, string? FallbackReason);
