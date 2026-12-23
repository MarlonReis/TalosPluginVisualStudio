using System.Threading;

namespace TalosStep.Ide.Engine.Features;

/// <summary>Reads feature files without starting anything.</summary>
public interface IFeatureAnalyzer
{
    /// <summary>Analyzes one text. A mistake in the text is a diagnostic, never an exception.</summary>
    /// <param name="path">Absolute path of the file. Its name takes part in generated case IDs.</param>
    /// <param name="text">The whole text.</param>
    /// <param name="version">The version of the text.</param>
    /// <param name="previous">The document that this one replaces, or null. It supplies the last valid tree.</param>
    /// <param name="cancellationToken">Stops the analysis.</param>
    FeatureDocument Analyze(string path, string text, int version, FeatureDocument? previous, CancellationToken cancellationToken);
}
