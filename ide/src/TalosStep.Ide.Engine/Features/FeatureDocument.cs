using System.Collections.Immutable;
using TalosStep.Gherkin;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Features;

/// <summary>One immutable version of a feature file.</summary>
/// <param name="Path">Absolute path of the file.</param>
/// <param name="Text">The analyzed text.</param>
/// <param name="Version">The version of the text.</param>
/// <param name="Tree">The tree without the broken parts, or null when nothing could be read.</param>
/// <param name="LastValidTree">The tree of the last version without syntax errors. It can belong to an older version.</param>
/// <param name="Cases">Every case of a valid file. In an invalid file, only the cases that no problem touches.</param>
/// <param name="Diagnostics">The problems, in file order.</param>
public sealed record FeatureDocument(
    string Path,
    string Text,
    int Version,
    FeatureSyntax? Tree,
    FeatureSyntax? LastValidTree,
    ImmutableArray<ScenarioCase> Cases,
    ImmutableArray<DiagnosticInfo> Diagnostics)
{
    /// <summary>True when the framework accepts the file.</summary>
    public bool IsValid => Diagnostics.IsEmpty;
}
