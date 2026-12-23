using System.Collections.Immutable;
using System.Linq;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Projects;

namespace TalosStep.Ide.Engine.Workspace;

/// <summary>The state of one project at one moment.</summary>
/// <param name="ProjectFile">Absolute path of the project.</param>
/// <param name="IsPartial">True when some files may be missing.</param>
/// <param name="Documents">Every feature, ordered by path.</param>
/// <param name="Bindings">The step definitions.</param>
/// <param name="Sources">The C# code that the definitions were read from.</param>
public sealed record ProjectSnapshot(
    string ProjectFile, bool IsPartial, ImmutableArray<FeatureDocument> Documents, BindingSnapshot Bindings, SourceCode Sources)
{
    /// <summary>Returns the document, or null when the project does not have it.</summary>
    public FeatureDocument? Find(string path) =>
        Documents.FirstOrDefault(document => ProjectPaths.Comparer.Equals(document.Path, path));
}
