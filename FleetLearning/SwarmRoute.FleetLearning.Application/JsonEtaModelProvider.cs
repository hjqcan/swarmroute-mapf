using System.Text.Json;
using SwarmRoute.Dispatch.Application.Contract;
using SwarmRoute.FleetLearning.Application.Contract;

namespace SwarmRoute.FleetLearning.Application;

/// <summary>The host supplies a trusted local path. Replacing the file only affects the next run.</summary>
public sealed class JsonEtaModelProvider(string? path) : IEtaModelProvider
{
    public EtaModelLoad Load(EtaScope scope)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new(null, "model-not-configured");
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length > 8 * 1024 * 1024)
                return new(null, "model-too-large");
            var artifact = JsonSerializer.Deserialize<EtaModel.Artifact>(input);
            if (artifact?.Model is not { } model || artifact.ModelVersion != model.ComputeVersion())
                return new(null, "invalid-model");
            if (model.Scope != scope)
                return new(null, "scope-mismatch");
            return new(new EtaEstimator(model));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or InvalidDataException or JsonException or NotSupportedException)
        {
            return new(null, "model-load-failed");
        }
    }
}
