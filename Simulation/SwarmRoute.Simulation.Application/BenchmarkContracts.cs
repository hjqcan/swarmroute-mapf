using SwarmRoute.Liveness.Application.Contract.Policy;
using SwarmRoute.PathPlanning.Domain.Shared.Enums;

namespace SwarmRoute.Simulation.Application;

/// <summary>A named MovingAI benchmark <c>.scen</c> file: one benchmark instance per fleet size.</summary>
/// <param name="Name">Display name, typically the file name.</param>
/// <param name="Text">The text of the <c>.scen</c> file (see <see cref="MovingAiScenarioParser"/>).</param>
public sealed record BenchmarkScenarioFile(string Name, string Text);

/// <summary>A named solver setup to compare: the planner plus the standoff-handling options of a run.</summary>
/// <param name="Name">Display name, unique within a benchmark request.</param>
/// <param name="Planner">See <see cref="SimulationRequest.Planner"/>.</param>
/// <param name="JointResolver">See <see cref="SimulationRequest.JointResolver"/>.</param>
/// <param name="StepAside">See <see cref="SimulationRequest.StepAside"/>.</param>
/// <param name="PreventDeadlockCycles">See <see cref="SimulationRequest.PreventDeadlockCycles"/>.</param>
public sealed record BenchmarkConfiguration(
    string Name,
    PlannerKind Planner,
    JointResolverKind JointResolver = JointResolverKind.None,
    bool StepAside = false,
    bool PreventDeadlockCycles = false);

/// <summary>
/// (v4 ScenarioBench) A batch comparison on one MovingAI benchmark map: every configuration runs every scenario file
/// at every fleet size (a fleet of <c>k</c> runs the first <c>k</c> tasks of a file, the standard MAPF protocol).
/// </summary>
/// <param name="MovingAiMap">The text of the <c>.map</c> file (see <see cref="MovingAiMapParser"/>).</param>
/// <param name="Scenarios">The <c>.scen</c> files belonging to the map; at least one.</param>
/// <param name="FleetSizes">The fleet sizes to run, each &gt;= 1; at least one.</param>
/// <param name="Configurations">The solver setups to compare; at least one, with unique names.</param>
public sealed record BenchmarkRequest(
    string MovingAiMap,
    IReadOnlyList<BenchmarkScenarioFile> Scenarios,
    IReadOnlyList<int> FleetSizes,
    IReadOnlyList<BenchmarkConfiguration> Configurations);

/// <summary>One configuration's aggregate over all scenario files at one fleet size.</summary>
/// <param name="Configuration">The <see cref="BenchmarkConfiguration.Name"/>.</param>
/// <param name="FleetSize">The number of AGVs.</param>
/// <param name="Instances">The number of instances run (one per scenario file).</param>
/// <param name="Solved">The instances that ended <c>Completed</c>: every AGV at its goal, no collision.</param>
/// <param name="SuccessRate"><see cref="Solved"/> / <see cref="Instances"/>.</param>
/// <param name="MeanFlowtimeTicks">Mean <see cref="StatsDto.FlowtimeTicks"/> (sum of arrival ticks) over the solved
/// instances; <see langword="null"/> when none was solved.</param>
/// <param name="MeanMakespanTicks">Mean <see cref="StatsDto.Ticks"/> (run length) over the solved instances;
/// <see langword="null"/> when none was solved.</param>
/// <param name="MeanRuntimeMs">Mean wall-clock time of a run over all instances, solved or not.</param>
public sealed record BenchmarkRowDto(
    string Configuration,
    int FleetSize,
    int Instances,
    int Solved,
    double SuccessRate,
    double? MeanFlowtimeTicks,
    double? MeanMakespanTicks,
    double MeanRuntimeMs);

/// <summary>The comparison table: one row per configuration and fleet size, in request order.</summary>
public sealed record BenchmarkResultDto(IReadOnlyList<BenchmarkRowDto> Rows);
