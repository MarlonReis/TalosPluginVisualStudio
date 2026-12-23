using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using TalosStep.Gherkin;

namespace TalosStep.Ide.Engine.Features;

/// <summary>Uses the reader of the framework. Only a file that the framework refuses goes through <see cref="FeatureRecovery"/>.</summary>
public sealed class FeatureAnalyzer : IFeatureAnalyzer
{
    public FeatureDocument Analyze(
        string path, string text, int version, FeatureDocument? previous, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FeatureSource source = new(Path.GetFileName(path), text);
        try
        {
            FeatureSyntax tree = FeaturePipeline.Default.Analyze(source);
            ImmutableArray<ScenarioCase> cases = new CaseExpander().Expand(tree);
            return new FeatureDocument(path, text, version, tree, tree, cases, []);
        }
        catch (FormatException)
        {
            return new FeatureRecovery(path, source, cancellationToken).Run(version, previous?.LastValidTree);
        }
    }
}
