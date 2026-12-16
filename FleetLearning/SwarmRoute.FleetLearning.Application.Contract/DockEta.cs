using SwarmRoute.Dispatch.Application.Contract;

namespace SwarmRoute.FleetLearning.Application.Contract;

/// <summary>Versioned feature/label definition shared by the recorder and the offline worker.</summary>
public static class DockEta
{
    public const string Source = "lifelong-discrete";
    public const string FeatureVersion = "assignment-to-first-dock/v1";

    public static bool Supports(EtaScope? scope) =>
        scope is { Source: Source, FeatureVersion: FeatureVersion, Unit: DurationUnit.FleetTick } &&
        !string.IsNullOrWhiteSpace(scope.SiteId) && !string.IsNullOrWhiteSpace(scope.MapVersion);
}
