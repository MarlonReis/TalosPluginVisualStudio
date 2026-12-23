using System.Collections.Immutable;

namespace TalosStep.Ide.Engine.Definitions;

/// <summary>The registries of a project at one moment.</summary>
public sealed record BindingSnapshot(ImmutableArray<TargetBindings> Targets);

/// <summary>The registries of one target framework.</summary>
/// <param name="Framework">For example <c>net10.0</c>.</param>
/// <param name="Registries">Every registry of the target.</param>
/// <param name="Suites">The registry of each suite class that uses exactly one. The key is the name of the class.</param>
public sealed record TargetBindings(
    string Framework,
    ImmutableArray<Registry> Registries,
    ImmutableDictionary<string, Registry> Suites)
{
    /// <summary>The registry of a suite class, or all registries when it is not certain.</summary>
    internal ImmutableArray<Registry> RegistriesOf(string suite) =>
        Suites.TryGetValue(suite, out Registry? registry) ? [registry] : Registries;
}
