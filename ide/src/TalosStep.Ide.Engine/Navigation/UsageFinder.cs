using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Results;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Navigation;

/// <summary>
/// Finds the steps that use each definition. It remembers the answer for each feature while the definitions stay the same, so a change
/// in one feature compares only that one again.
/// </summary>
public sealed class UsageFinder(IStepMatcher matcher, ICaseResults results)
{
    private readonly ConditionalWeakTable<BindingSnapshot, ConditionalWeakTable<FeatureDocument, Use[]>> known = [];

    /// <summary>The definitions of one C# file with the cases that use them, in file order.</summary>
    public UsageListResult List(ProjectSnapshot project, string path, CancellationToken cancellationToken)
    {
        DefinitionDetails[] definitions =
        [
            .. DefinitionDetails.All(project.Bindings).Values
                .Where(item => ProjectPaths.Comparer.Equals(item.Info.Position.Path, path))
                .OrderBy(item => item.Info.Position.Line)
                .ThenBy(item => item.Info.Position.Column),
        ];
        ILookup<SourcePosition, Use> uses = Find(project, cancellationToken);
        Func<FeatureDocument, string, CaseResult?> known = results.Open(project);
        return new UsageListResult
        {
            IsPartial = project.IsPartial || !project.Documents.All(document => document.IsValid),
            Definitions =
            [
                .. definitions.Select(item => new DefinitionUsages
                {
                    Definition = item.Info,
                    End = EndOf(project.Sources.CallAt(item.Info.Position)),
                    ContextType = item.ContextType,
                    Cases = [.. uses[item.Info.Position].GroupBy(use => use.Case).Select(group => Describe(project, known, group))],
                }),
            ],
        };
    }

    /// <summary>The steps that use at least one of the definitions, as written in the files.</summary>
    public ImmutableArray<(string Path, TextRange Range)> FindSteps(
        ProjectSnapshot project, IEnumerable<SourcePosition> definitions, CancellationToken cancellationToken)
    {
        ILookup<SourcePosition, Use> uses = Find(project, cancellationToken);
        return
        [
            .. definitions.SelectMany(definition => uses[definition])
                .Select(use => use.Step.Position)
                .Distinct()
                .GroupBy(position => position.Path)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .SelectMany(group =>
                {
                    EditorDocument editor = new(project.Find(group.Key)!);
                    return group.OrderBy(position => position.Line).Select(position => (group.Key, editor.Sentence(position.Line - 1)));
                }),
        ];
    }

    /// <summary>The cases of one feature in file order, with the last result of the ones that ran.</summary>
    public ResultListResult ListResults(ProjectSnapshot project, FeatureDocument document)
    {
        Func<FeatureDocument, string, CaseResult?> last = results.Open(project);
        return new ResultListResult
        {
            Cases = [.. document.Cases.Select(item => new CaseResultInfo(item.Id, item.Origin.Line, last(document, item.Id)))],
        };
    }

    /// <summary>Every case of the project with its last result.</summary>
    public CaseListResult ListCases(ProjectSnapshot project, ICaseCatalog catalog)
    {
        Func<FeatureDocument, string, CaseResult?> last = results.Open(project);
        return new CaseListResult
        {
            IsPartial = project.IsPartial,
            Features =
            [
                .. project.Documents.Select(document => new CaseFeature
                {
                    Path = document.Path,
                    Name = document.Tree?.Name,
                    IsValid = document.IsValid,
                    Cases = [.. catalog.List(document).Select(item => new CaseItem(item, last(document, item.Id)))],
                }),
            ],
        };
    }

    private static SourcePosition EndOf(InvocationExpressionSyntax call)
    {
        FileLinePositionSpan span = call.GetLocation().GetLineSpan();
        return new SourcePosition(span.Path, span.EndLinePosition.Line + 1, span.EndLinePosition.Character + 1);
    }

    private CaseUsage Describe(
        ProjectSnapshot project, Func<FeatureDocument, string, CaseResult?> last, IGrouping<ScenarioCase, Use> uses) => new()
    {
        FeaturePath = uses.First().Step.Position.Path,
        FeatureName = uses.Key.Feature,
        CaseId = uses.Key.Id,
        Title = uses.Key.Title,
        Line = (uses.Key.Example ?? uses.Key.Origin).Line,
        Steps = [.. uses.Select(use => use.Step)],
        Result = last(project.Find(uses.First().Step.Position.Path)!, uses.Key.Id),
    };

    private ILookup<SourcePosition, Use> Find(ProjectSnapshot project, CancellationToken cancellationToken)
    {
        ConditionalWeakTable<FeatureDocument, Use[]> features = known.GetValue(project.Bindings, _ => []);
        return project.Documents
            .SelectMany(document => features.GetValue(document, _ => Collect(project, document, cancellationToken)))
            .ToLookup(use => use.Definition);
    }

    private Use[] Collect(ProjectSnapshot project, FeatureDocument document, CancellationToken cancellationToken)
    {
        // The matcher gives each different step once. Every case that has the step uses the definition.
        Dictionary<(int Line, int? Example), StepMatch> matches = matcher
            .Match(document, project.Bindings, project.IsPartial, cancellationToken).Steps
            .ToDictionary(match => (match.Position.Line, match.ExampleLine));
        return
        [
            .. document.Cases.SelectMany(item => item.Steps, (item, step) => (
                    Case: item,
                    Match: matches.GetValueOrDefault((step.Origin.Line, item.Example?.Line)) ?? matches[(step.Origin.Line, null)]))
                .SelectMany(pair => pair.Match.Definitions, (pair, definition) => new Use(
                    definition,
                    pair.Case,
                    new StepUsage(pair.Match.Position, pair.Match.Text, pair.Match.Status == StepStatus.Ambiguous))),
        ];
    }

    private sealed record Use(SourcePosition Definition, ScenarioCase Case, StepUsage Step);
}
