using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SwarmRoute.FleetLearning.Application;
using SwarmRoute.FleetLearning.Application.Contract;

if (args.Length != 4 ||
    !long.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var cutoff) ||
    !Enum.TryParse<EtaModelKind>(args[2], ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
{
    Console.Error.WriteLine("Usage: SwarmRoute.FleetLearning.Worker <run.json> <cutoff-tick> <Median|Regression> <new-model.json>");
    return 2;
}

var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    Converters = { new JsonStringEnumConverter() },
    RespectRequiredConstructorParameters = true,
    WriteIndented = true
};
try
{
    // Require the full Host envelope so failed or colliding runs cannot silently lose their status.
    using var input = File.OpenRead(args[0]);
    var run = JsonSerializer.Deserialize<SimulationCapture>(input, options);
    if (run?.Stats is not { Status: "Completed", Collisions: 0 } ||
        run.FleetLearning is not { } capture || capture.HorizonTicks != run.Stats.Ticks)
        throw new InvalidDataException("A completed, collision-free Host response with FleetLearning is required.");
    var result = EtaTrainer.Train(capture, cutoff, kind);

    // Refuse to overwrite a previously reviewed artifact (or the only copy of the input).
    using (var output = new FileStream(args[3], FileMode.CreateNew, FileAccess.Write, FileShare.None))
        result.Model.Save(output);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        ModelVersion = result.Model.ComputeVersion(), result.Model.Kind, result.Model.Scope,
        result.Model.CutoffTick, result.Evaluation
    }, options));
    return 0;
}
catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or ArgumentException
                           or UnauthorizedAccessException or InvalidOperationException or FormatException)
{
    Console.Error.WriteLine($"FleetLearning: {ex.Message}");
    return 1;
}

internal sealed record SimulationCapture(RunStats Stats, FleetLearningReport FleetLearning);
internal sealed record RunStats(string Status, int Collisions, long Ticks);
