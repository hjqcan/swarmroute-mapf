using System.Diagnostics;

namespace SwarmRoute.Simulation.Application;

/// <inheritdoc cref="IBenchmarkService"/>
public sealed class BenchmarkService : IBenchmarkService
{
    private const string SolvedStatus = "Completed";

    private readonly ISimulationService _simulation;

    public BenchmarkService(ISimulationService simulation)
        => _simulation = simulation ?? throw new ArgumentNullException(nameof(simulation));

    /// <inheritdoc />
    public async Task<BenchmarkResultDto> RunAsync(BenchmarkRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);

        var rows = new List<BenchmarkRowDto>(request.Configurations.Count * request.FleetSizes.Count);
        foreach (var configuration in request.Configurations)
        {
            foreach (var fleetSize in request.FleetSizes)
            {
                var solvedRuns = new List<StatsDto>();
                var totalRuntimeMs = 0.0;
                foreach (var scenario in request.Scenarios)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var stopwatch = Stopwatch.StartNew();
                    var result = await _simulation
                        .RunAsync(InstanceRequest(request, configuration, fleetSize, scenario), cancellationToken)
                        .ConfigureAwait(false);
                    totalRuntimeMs += stopwatch.Elapsed.TotalMilliseconds;

                    if (result.Stats.Status == SolvedStatus)
                        solvedRuns.Add(result.Stats);
                }

                var instances = request.Scenarios.Count;
                rows.Add(new BenchmarkRowDto(
                    configuration.Name,
                    fleetSize,
                    instances,
                    solvedRuns.Count,
                    (double)solvedRuns.Count / instances,
                    solvedRuns.Count == 0 ? null : solvedRuns.Average(stats => stats.FlowtimeTicks),
                    solvedRuns.Count == 0 ? null : solvedRuns.Average(stats => stats.Ticks),
                    totalRuntimeMs / instances));
            }
        }

        return new BenchmarkResultDto(rows);
    }

    private static SimulationRequest InstanceRequest(
        BenchmarkRequest request, BenchmarkConfiguration configuration, int fleetSize, BenchmarkScenarioFile scenario)
        => new(
            // The imported map replaces the grid size.
            Width: 1,
            Height: 1,
            AgvCount: fleetSize,
            Planner: configuration.Planner,
            StepAside: configuration.StepAside,
            PreventDeadlockCycles: configuration.PreventDeadlockCycles,
            JointResolver: configuration.JointResolver,
            MovingAiMap: request.MovingAiMap,
            MovingAiScenario: scenario.Text);

    private static void Validate(BenchmarkRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.MovingAiMap))
            throw new ArgumentException("A benchmark needs MovingAiMap (the text of a .map file).", nameof(request));
        if (request.Scenarios is null || request.Scenarios.Count == 0
            || request.Scenarios.Any(scenario => scenario is null || string.IsNullOrWhiteSpace(scenario.Text)))
            throw new ArgumentException("A benchmark needs at least one scenario, each with the text of a .scen file.", nameof(request));
        if (request.FleetSizes is null || request.FleetSizes.Count == 0 || request.FleetSizes.Any(size => size < 1))
            throw new ArgumentException("A benchmark needs at least one fleet size, each >= 1.", nameof(request));
        if (request.Configurations is null || request.Configurations.Count == 0
            || request.Configurations.Any(configuration => configuration is null || string.IsNullOrWhiteSpace(configuration.Name)))
            throw new ArgumentException("A benchmark needs at least one named configuration.", nameof(request));
        if (request.Configurations.Select(configuration => configuration.Name).Distinct(StringComparer.Ordinal).Count()
            != request.Configurations.Count)
            throw new ArgumentException("Benchmark configuration names must be unique.", nameof(request));
    }
}
