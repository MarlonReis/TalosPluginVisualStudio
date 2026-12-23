using System.Collections.Immutable;

namespace TalosStep.Ide.Engine.Projects;

/// <summary>The files of one project.</summary>
/// <param name="ProjectFile">Absolute path of the project.</param>
/// <param name="IsPartial">True when MSBuild did not supply the files, or when a limit left files out.</param>
/// <param name="Targets">One entry for each target framework.</param>
/// <param name="FeatureFiles">The <c>.feature</c> files of all targets.</param>
public sealed record ProjectSources(
    string ProjectFile,
    bool IsPartial,
    ImmutableArray<ProjectTarget> Targets,
    ImmutableArray<string> FeatureFiles);

/// <summary>What the compiler would receive for one target framework.</summary>
/// <param name="Framework">For example <c>net10.0</c>. Empty when the project was not evaluated.</param>
/// <param name="SourceFiles">The C# files, including the ones of referenced projects that use TalosStep.</param>
/// <param name="References">Assemblies of NuGet packages. The base libraries and TalosStep.Gherkin are not here.</param>
/// <param name="Symbols">Conditional compilation symbols.</param>
/// <param name="GlobalUsings">The text after <c>global using</c>, without the semicolon.</param>
public sealed record ProjectTarget(
    string Framework,
    ImmutableArray<string> SourceFiles,
    ImmutableArray<string> References,
    ImmutableArray<string> Symbols,
    ImmutableArray<string> GlobalUsings)
{
    /// <summary>False when <see cref="GlobalUsings"/> is a guess. It is good enough to read code, but not to write it.</summary>
    public bool AreUsingsCertain { get; init; } = true;
}
