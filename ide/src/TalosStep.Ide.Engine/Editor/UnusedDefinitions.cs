using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>
/// Finds definitions that no step uses. It remembers what each feature uses, so after a change in one feature only that one is
/// compared again.
/// </summary>
public sealed class UnusedDefinitions
{
    private BindingSnapshot? bindings;
    private Dictionary<FeatureDocument, HashSet<SourcePosition>> used = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Returns the problems of each C# file of the project folder, or null when a feature has errors, because its missing steps would
    /// make definitions look unused.
    /// </summary>
    public ImmutableDictionary<string, ImmutableArray<EditorProblem>>? Find(ProjectSnapshot project, CancellationToken cancellationToken)
    {
        if (!project.Documents.All(document => document.IsValid))
        {
            return null;
        }

        Dictionary<FeatureDocument, HashSet<SourcePosition>> known = ReferenceEquals(bindings, project.Bindings) ? used : [];
        Dictionary<FeatureDocument, HashSet<SourcePosition>> current = new(ReferenceEqualityComparer.Instance);
        foreach (FeatureDocument document in project.Documents)
        {
            current.Add(document, known.TryGetValue(document, out HashSet<SourcePosition>? found)
                ? found
                : Collect(document, project.Bindings, cancellationToken));
        }

        (bindings, used) = (project.Bindings, current);
        HashSet<SourcePosition> all = [.. current.Values.SelectMany(positions => positions)];
        return DefinitionDetails.All(project.Bindings).Values
            .Where(item => item.Info.Status == DefinitionStatus.Resolved
                && !all.Contains(item.Info.Position)
                && ProjectPaths.IsInsideProject(project.ProjectFile, item.Info.Position.Path))
            .OrderBy(item => item.Info.Position.Line)
            .ThenBy(item => item.Info.Position.Column)
            .GroupBy(item => item.Info.Position.Path, ProjectPaths.Comparer)
            .ToImmutableDictionary(group => group.Key, group => group.Select(Describe).ToImmutableArray(), ProjectPaths.Comparer);
    }

    private static EditorProblem Describe(DefinitionDetails item) => new(
        ProblemCodes.UnusedDefinition,
        DiagnosticSeverity.Information,
        item.NameRange,
        $"No step of this project uses \"{item.Info.Text}\".",
        []);

    private static HashSet<SourcePosition> Collect(FeatureDocument document, BindingSnapshot bindings, CancellationToken cancellationToken)
    {
        string suite = SuiteNames.For(document.Path);
        string[] texts = [.. document.Cases.SelectMany(item => item.Steps).Select(step => step.Text).Distinct()];
        HashSet<SourcePosition> result = [];
        foreach (TargetBindings target in bindings.Targets)
        {
            foreach (Registry registry in target.RegistriesOf(suite))
            {
                foreach (string text in texts)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    result.UnionWith(registry.Match(text).Definitions.Select(definition => definition.Position));
                }
            }
        }

        return result;
    }
}
