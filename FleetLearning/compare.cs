#:property PublishAot=false
#:project ../host/SwarmRoute.Host/SwarmRoute.Host.csproj

// Run from the repository root with: dotnet run --file FleetLearning/compare.cs
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SwarmRoute.Dispatch.Application.Contract;
using SwarmRoute.FleetLearning.Application;
using SwarmRoute.FleetLearning.Application.Contract;
using SwarmRoute.Host.Adapters;
using SwarmRoute.Simulation.Application;

var layout = new SimulationRequest(Width: 36, Height: 3, AgvCount: 3, Seed: 7,
    ScenarioMode: ScenarioMode.LifelongDispatch, LifelongHorizonTicks: 540);

async Task<SimulationResultDto> Run(int taskSeed, DispatchEtaMode mode, IEtaModelProvider? provider = null)
{
    var service = new SimulationService(new GridFieldFactory(), new FleetLoopDriver(),
        new InMemorySimulationEngineFactory(), NullLogger<SimulationService>.Instance, provider);
    var result = await service.RunAsync(layout with { LifelongTaskSeed = taskSeed, FleetLearning = mode });
    if (result.Stats is not { Status: "Completed", Collisions: 0 } ||
        result.FleetLearning is not { CaptureComplete: true, ModelIssue: null })
        throw new InvalidOperationException($"Check run {taskSeed}/{mode}: {result.Stats}, {result.FleetLearning?.ModelIssue}");
    return result;
}

static void Print(int seed, string policy, SimulationResultDto result)
{
    var r = result.FleetLearning!;
    Console.WriteLine($"{seed,4} {policy,-11} {r.Opportunities,5} {r.Scored,6} {r.Fallbacks,5} {r.Disagreements,7} " +
        $"{r.Changed,7} {result.Lifelong!.TasksCompleted,5} {r.UnfinishedCount,6} {r.P95ReleaseToDockTicks,6} " +
        $"{r.P95AssignToDockTicks,6} {result.Stats.Replans,7} {result.Stats.Collisions,6}");
}

var training = (await Run(1, DispatchEtaMode.Collect)).FleetLearning!;
var directory = Directory.CreateTempSubdirectory("swarmroute-eta-");
try
{
    var models = new Dictionary<EtaModelKind, IEtaModelProvider>();
    foreach (var kind in Enum.GetValues<EtaModelKind>())
    {
        var fit = EtaTrainer.Train(training, cutoffTick: 300, kind);
        if (kind == EtaModelKind.Median)
            Console.WriteLine(JsonSerializer.Serialize(fit.Evaluation));
        string path = Path.Combine(directory.FullName, $"{kind}.json");
        using (var stream = File.Create(path))
            fit.Model.Save(stream);
        models.Add(kind, new JsonEtaModelProvider(path));
    }

    Console.WriteLine("seed policy        opp scored  back suggest changed  done   open relP95 asgP95 replans  crash");
    for (int seed = 2; seed <= 6; ++seed)
    {
        var baseline = await Run(seed, DispatchEtaMode.Collect);
        Print(seed, "Priority", baseline);
        foreach (var (kind, provider) in models)
        {
            var shadow = await Run(seed, DispatchEtaMode.Shadow, provider);
            if (shadow.FleetLearning!.Changed != 0 ||
                JsonSerializer.Serialize(shadow.Timeline) != JsonSerializer.Serialize(baseline.Timeline))
                throw new InvalidOperationException($"Shadow changed execution on seed {seed}.");
            Print(seed, $"{kind}-S", shadow);
            Print(seed, $"{kind}-A", await Run(seed, DispatchEtaMode.Apply, provider));
        }
    }
}
finally
{
    directory.Delete(recursive: true);
}
