using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Matching;

/// <summary>Uses the rule of the framework, and lowers a problem to a warning when the analysis cannot be sure.</summary>
public sealed class StepMatcher : IStepMatcher
{
    /// <summary>In several registries, one that accepts the step is enough.</summary>
    private static readonly ImmutableArray<StepStatus> _preference =
        [StepStatus.Matched, StepStatus.TimedOut, StepStatus.Ambiguous, StepStatus.Undefined];

    public StepMatchResult Match(
        FeatureDocument document, BindingSnapshot bindings, bool isPartial, CancellationToken cancellationToken)
    {
        string suite = SuiteNames.For(document.Path);
        TargetMatcher[] targets =
        [
            .. bindings.Targets.Select(target =>
                new TargetMatcher(target.Framework, target.RegistriesOf(suite), target.Suites.ContainsKey(suite))),
        ];
        Dictionary<int, string> written = WrittenTexts(document);
        HashSet<(int Line, int? Example, string Text)> seen = [];
        List<StepMatch> steps = [];
        foreach (ScenarioCase item in document.Cases)
        {
            foreach (Step step in item.Steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int? example = step.Text == written[step.Origin.Line] ? null : item.Example!.Line;
                if (seen.Add((step.Origin.Line, example, step.Text)))
                {
                    (string Framework, Outcome Outcome)[] results =
                        [.. targets.Select(target => (target.Framework, target.Match(step.Text)))];
                    (string framework, Outcome outcome) = results.MaxBy(result => (result.Outcome.Severity, result.Outcome.Status));
                    steps.Add(new StepMatch
                    {
                        CaseId = item.Id,
                        Position = new SourcePosition(document.Path, step.Origin.Line, step.Origin.Column),
                        Text = step.Text,
                        ExampleLine = example,
                        Status = outcome.Status,
                        Severity = outcome.Severity,
                        TargetFramework = framework,

                        // Another framework can use another definition, when the code has #if.
                        Definitions =
                        [
                            .. results.Where(result => result.Outcome.Status == outcome.Status)
                                .SelectMany(result => result.Outcome.Definitions)
                                .Distinct(),
                        ],
                    });
                }
            }
        }

        return new StepMatchResult
        {
            Path = document.Path,
            Version = document.Version,
            IsPartial = isPartial,
            IsAssociationCertain = targets.All(target => target.IsCertain),
            Steps = steps,
        };
    }

    /// <summary>The text of each step before the placeholders were replaced, by line. A document with cases always has a tree.</summary>
    private static Dictionary<int, string> WrittenTexts(FeatureDocument document)
    {
        if (document.Tree is not { } tree)
        {
            return [];
        }

        IEnumerable<StepSyntax> backgrounds = tree.Rules.Select(rule => rule.Background).Append(tree.Background)
            .OfType<BackgroundSyntax>().SelectMany(background => background.Steps);
        return tree.Scenarios.Concat(tree.Rules.SelectMany(rule => rule.Scenarios))
            .SelectMany(scenario => scenario.Steps)
            .Concat(backgrounds)
            .ToDictionary(step => step.At.Line, step => step.Text);
    }

    private sealed record Outcome(StepStatus Status, DiagnosticSeverity Severity, IReadOnlyList<SourcePosition> Definitions);

    private sealed class TargetMatcher(string framework, ImmutableArray<Registry> registries, bool isCertain)
    {
        private readonly Dictionary<string, Outcome> known = [];

        public string Framework => framework;

        public bool IsCertain => isCertain;

        public Outcome Match(string text)
        {
            if (!known.TryGetValue(text, out Outcome? outcome))
            {
                outcome = Compare(text);
                known.Add(text, outcome);
            }

            return outcome;
        }

        private Outcome Compare(string text)
        {
            RegistryMatch[] matches = [.. registries.Select(registry => registry.Match(text))];
            StepStatus status = _preference.FirstOrDefault(item => matches.Any(match => match.Status == item), StepStatus.Undefined);
            RegistryMatch[] chosen = [.. matches.Where(match => match.Status == status)];
            DiagnosticSeverity severity = status == StepStatus.Matched ? DiagnosticSeverity.Information
                : isCertain && chosen.All(match => match.IsCertain) ? DiagnosticSeverity.Error
                : DiagnosticSeverity.Warning;
            return new Outcome(
                status,
                severity,
                [.. chosen.SelectMany(match => match.Definitions).Select(definition => definition.Position).Distinct()]);
        }
    }
}
