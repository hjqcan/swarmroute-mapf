namespace SwarmRoute.Simulation.Application;

/// <summary>
/// (v4 ScenarioBench) Runs MovingAI benchmark instances in batch through <see cref="ISimulationService"/> and
/// aggregates success rate, flowtime, makespan and runtime per solver configuration and fleet size.
/// </summary>
public interface IBenchmarkService
{
    /// <summary>Runs every configuration on every scenario file at every fleet size.</summary>
    /// <exception cref="ArgumentException">When the request, the map or a scenario file is invalid.</exception>
    Task<BenchmarkResultDto> RunAsync(BenchmarkRequest request, CancellationToken cancellationToken = default);
}
