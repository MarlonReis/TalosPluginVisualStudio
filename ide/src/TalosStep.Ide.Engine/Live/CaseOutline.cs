using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Live;

/// <summary>One step as the user wrote it, with the values of its example.</summary>
public sealed record OutlineStep(string Keyword, string Text, SourcePosition Position, SourcePosition? Definition);

/// <summary>What a case will do. The channel never sends a sentence, so the sentences come from the feature.</summary>
public sealed record CaseOutline(string CaseId, string Title, string FeaturePath, ImmutableArray<OutlineStep> Steps)
{
    /// <summary>The row of the examples, or null.</summary>
    public int? ExampleLine { get; init; }

    /// <summary>Reads the outlines of some cases in the order of the files.</summary>
    public static ImmutableArray<CaseOutline> Read(
        ProjectSnapshot project, IEnumerable<string> caseIds, IStepMatcher matcher, CancellationToken cancellationToken)
    {
        HashSet<string> wanted = new(caseIds, StringComparer.OrdinalIgnoreCase);
        ImmutableArray<CaseOutline>.Builder result = ImmutableArray.CreateBuilder<CaseOutline>();
        foreach (FeatureDocument document in project.Documents)
        {
            ScenarioCase[] cases = [.. document.Cases.Where(item => wanted.Contains(item.Id))];
            if (cases.Length == 0)
            {
                continue;
            }

            Dictionary<(int Line, int? Example), StepMatch> matches = matcher
                .Match(document, project.Bindings, project.IsPartial, cancellationToken).Steps
                .ToDictionary(match => (match.Position.Line, match.ExampleLine));
            result.AddRange(cases.Select(item => new CaseOutline(
                item.Id,
                item.Title,
                document.Path,
                [
                    .. item.Steps.Select(step => new OutlineStep(
                        step.Keyword.Trim(),
                        step.Text,
                        new SourcePosition(document.Path, step.Origin.Line, 1),
                        (matches.GetValueOrDefault((step.Origin.Line, item.Example?.Line)) ?? matches[(step.Origin.Line, null)]).Definitions is [var only] ? only : null)),
                ])
            {
                ExampleLine = item.Example?.Line,
            }));
        }

        return result.ToImmutable();
    }
}
