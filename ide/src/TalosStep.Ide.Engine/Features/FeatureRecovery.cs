using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using TalosStep.Gherkin;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Features;

/// <summary>
/// Finds more than the first problem of a file. The framework stops at the first one, so this class blanks the refused lines and asks
/// the framework again. Then it validates and expands each scenario alone. A problem that a missing line can cause is not reported.
/// </summary>
internal sealed class FeatureRecovery(string path, FeatureSource source, CancellationToken cancellationToken)
{
    private static readonly Regex _located = new(@"\G\((\d+),(\d+)\): (.*)", RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// <summary>Limits the work on a file that is not Gherkin at all.</summary>
    internal const int MaxAttempts = 50;

    private readonly FeatureLines lines = new(source.Text);
    private readonly List<Range> damaged = [];
    private readonly HashSet<DiagnosticInfo> diagnostics = [];
    private readonly Dictionary<string, SourcePosition> ids = new(StringComparer.OrdinalIgnoreCase);
    private readonly ImmutableArray<ScenarioCase>.Builder cases = ImmutableArray.CreateBuilder<ScenarioCase>();

    public FeatureDocument Run(int version, FeatureSyntax? lastValidTree)
    {
        FeatureSyntax? tree = Parse();
        bool hasSyntaxErrors = diagnostics.Count > 0;
        if (tree is not null)
        {
            CheckScenarios(tree);
        }

        return new FeatureDocument(
            path,
            source.Text,
            version,
            tree,
            hasSyntaxErrors ? lastValidTree ?? tree : tree,
            cases.ToImmutable(),
            [.. diagnostics.OrderBy(item => item.Position.Line)]);
    }

    private FeatureSyntax? Parse()
    {
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FeatureParser().Parse(new FeatureLexer().Tokenize(source with { Text = lines.Text }));
            }
            catch (FormatException exception)
            {
                (SourcePosition position, string message) = Read(exception);
                int index = position.Line - 1;
                if (!damaged.Any(range => Contains(range, index)))
                {
                    Report(position, message.Contains("dialect", StringComparison.Ordinal) ? DiagnosticCode.Language : DiagnosticCode.Syntax, message);
                }

                if (!lines.HasFeature || lines.Remove(index) is not { } range)
                {
                    return null;
                }

                damaged.Add(range);
            }
        }

        return null;
    }

    internal void CheckScenarios(FeatureSyntax tree)
    {
        bool featureDamaged = IsDamaged(tree.Background?.At);
        foreach (ScenarioSyntax scenario in tree.Scenarios)
        {
            Check(tree with { Scenarios = [scenario], Rules = [] }, scenario, featureDamaged);
        }

        foreach (RuleSyntax rule in tree.Rules)
        {
            bool ruleDamaged = featureDamaged || IsDamaged(rule.Background?.At);
            foreach (ScenarioSyntax scenario in rule.Scenarios)
            {
                RuleSyntax alone = rule with { Scenarios = [scenario] };
                Check(tree with { Scenarios = [], Rules = [alone] }, scenario, ruleDamaged);
            }
        }
    }

    private void Check(FeatureSyntax feature, ScenarioSyntax scenario, bool backgroundDamaged)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool isDamaged = backgroundDamaged || IsDamaged(scenario.At);
        bool isValid = true;
        try
        {
            new SyntaxValidator().Validate(feature);
        }
        catch (FormatException exception)
        {
            isValid = false;
            ReportUnless(isDamaged, exception, DiagnosticCode.Structure);
        }

        if (!scenario.IsOutline)
        {
            Expand(feature, isDamaged || !isValid);
        }
        else if (isValid)
        {
            foreach (ExamplesSyntax group in scenario.Examples)
            {
                foreach (TableRowSyntax row in group.Rows.Skip(1))
                {
                    ScenarioSyntax single = scenario with { Examples = [group with { Rows = [group.Rows[0], row] }] };
                    Expand(Replace(feature, single), isDamaged);
                }
            }
        }
    }

    /// <summary>Expands a feature with one case. Its ID is compared even when the case itself is not usable.</summary>
    private void Expand(FeatureSyntax feature, bool isDamaged)
    {
        ScenarioCase item;
        try
        {
            item = new CaseExpander().Expand(feature)[0];
        }
        catch (FormatException exception)
        {
            // The feature has one case, so its ID can only be blank and not repeated.
            bool isBlankId = exception.Message.EndsWith("case ID.", StringComparison.Ordinal);
            ReportUnless(isDamaged, exception, isBlankId ? DiagnosticCode.BlankCaseId : DiagnosticCode.Example);
            return;
        }

        SourcePosition position = PositionOf(item.Example ?? item.Origin);
        if (!ids.TryAdd(item.Id, position))
        {
            Report(position, DiagnosticCode.DuplicateCaseId, "Blank or duplicate case ID.", ids[item.Id]);
        }
        else if (!isDamaged)
        {
            cases.Add(item);
        }
    }

    private static FeatureSyntax Replace(FeatureSyntax feature, ScenarioSyntax scenario) => feature.Rules.IsEmpty
        ? feature with { Scenarios = [scenario] }
        : feature with { Rules = [feature.Rules[0] with { Scenarios = [scenario] }] };

    private bool IsDamaged(Location? at)
    {
        if (at is null)
        {
            return false;
        }

        int header = at.Line - 1;
        return damaged.Any(range => range.Start.Value < lines.EndOfScenario(header) && range.End.Value > header);
    }

    private static bool Contains(Range range, int index) => index >= range.Start.Value && index < range.End.Value;

    private void ReportUnless(bool isDamaged, FormatException exception, DiagnosticCode code)
    {
        if (!isDamaged)
        {
            (SourcePosition position, string message) = Read(exception);
            Report(position, code, message);
        }
    }

    private void Report(SourcePosition position, DiagnosticCode code, string message, SourcePosition? related = null) =>
        diagnostics.Add(new DiagnosticInfo(
            position,
            Math.Max(position.Column, lines.EndColumn(position.Line - 1)),
            code,
            DiagnosticSeverity.Error,
            message)
        {
            Related = related,
        });

    /// <summary>Every failure of the framework has the text <c>file(line,column): message</c>.</summary>
    private (SourcePosition Position, string Message) Read(FormatException exception)
    {
        Match match = _located.Match(exception.Message, source.File.Length);
        return (
            new SourcePosition(path, Number(match.Groups[1]), Number(match.Groups[2])),
            match.Groups[3].Value);
    }

    private SourcePosition PositionOf(Location at) => new(path, at.Line, at.Column);

    private static int Number(Group group) => int.Parse(group.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);
}
