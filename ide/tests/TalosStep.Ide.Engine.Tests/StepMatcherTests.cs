using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class StepMatcherTests
{
    private const string Slow = "(a+)+$";
    private static readonly string _hostile = new string('a', 60) + "!";

    private int line;

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void OneDefinitionMatches()
    {
        StepMatch step = Match("Given I add 5", Suite(Registry(Sentence("other"), Pattern(@"I add (\d+)")))).Steps.Single();

        Assert.AreEqual((StepStatus.Matched, DiagnosticSeverity.Information), (step.Status, step.Severity));
        Assert.AreEqual(2, step.Definitions.Single().Line);
        Assert.AreEqual(new SourcePosition("/p/Login.feature", 3, 1), step.Position);
        Assert.IsNull(step.ExampleLine);
        Assert.AreEqual("net10.0", step.TargetFramework);
    }

    [TestMethod]
    public void OneMatchIsCertain() => Assert.IsTrue(Registry(Sentence("a"), Define(null, DefinitionForm.Pattern, DefinitionStatus.Unresolved)).Match("a").IsCertain);

    [TestMethod]
    public void CertainProblemsAreErrors()
    {
        StepMatchResult result = Match(
            "Given missing\nWhen twice\nThen twice", Suite(Registry(Sentence("twice"), Pattern("tw.*"))));

        Assert.IsTrue(result.IsAssociationCertain);
        CollectionAssert.AreEqual(
            new[] { "Undefined Error 0", "Ambiguous Error 2", "Ambiguous Error 2" },
            result.Steps.Select(step => $"{step.Status} {step.Severity} {step.Definitions.Count}").ToArray());
    }

    [TestMethod]
    [DataRow(DefinitionStatus.Unresolved)]
    [DataRow(DefinitionStatus.InvalidPattern)]
    public void UndefinedIsAWarningWhenADefinitionIsUnknown(DefinitionStatus status)
    {
        StepMatch step = Match("Given a", Suite(Registry(Define(null, DefinitionForm.Pattern, status)))).Steps.Single();

        Assert.AreEqual((StepStatus.Undefined, DiagnosticSeverity.Warning), (step.Status, step.Severity));
    }

    [TestMethod]
    public void UndefinedIsAWarningInAnIncompleteRegistry() => Assert.AreEqual(
        DiagnosticSeverity.Warning,
        Match("Given a", Suite(new Registry(new("/p/A.cs", 1, 1), "W", false, []))).Steps.Single().Severity);

    [TestMethod]
    public void AmbiguityThatNeedsABranchIsAWarning() => Assert.AreEqual(
        DiagnosticSeverity.Warning,
        Match("Given a", Suite(Registry(Sentence("a"), Define("a", DefinitionForm.Sentence, isConditional: true)))).Steps.Single().Severity);

    [TestMethod]
    public void DifferentRegistriesAreNeverAmbiguous()
    {
        StepMatchResult result = Match(
            "Given both\nWhen first\nThen none\nAnd twice",
            Loose(Registry(Sentence("both"), Sentence("first"), Sentence("twice"), Sentence("twice")), Registry(Sentence("both"))));

        Assert.IsFalse(result.IsAssociationCertain);
        CollectionAssert.AreEqual(
            new[] { "Matched Information 2", "Matched Information 1", "Undefined Warning 0", "Ambiguous Warning 2" },
            result.Steps.Select(step => $"{step.Status} {step.Severity} {step.Definitions.Count}").ToArray());
    }

    [TestMethod]
    public void ProjectWithoutRegistriesGivesWarnings() => Assert.AreEqual(
        (StepStatus.Undefined, DiagnosticSeverity.Warning),
        Match("Given a", Loose()).Steps.Select(step => (step.Status, step.Severity)).Single());

    [TestMethod]
    public void WorstTargetFrameworkIsReported()
    {
        StepMatch step = Match(
            "Given a", Suite(Registry(Sentence("a"))), Suite(Registry()) with { Framework = "net8.0" }).Steps.Single();

        Assert.AreEqual((StepStatus.Undefined, "net8.0"), (step.Status, step.TargetFramework));
    }

    [TestMethod]
    public void OutlineProblemsNameTheExampleRow()
    {
        StepMatchResult result = MatchText(
            """
            Feature: F
            Background:
            Given ready
            Rule: r
            Background:
            Given steady
            Scenario Outline: o
            When I add <n>
            Then done
            Examples:
            | n |
            | 1 |
            | x |
            | 1 |
            """,
            Suite(Registry(Pattern(@"I add (\d)"), Sentence("ready"), Sentence("steady"), Sentence("done"))));

        CollectionAssert.AreEqual(
            new[] { "3 - Matched", "6 - Matched", "8 12 Matched", "9 - Matched", "8 13 Undefined", "8 14 Matched" },
            result.Steps.Select(step => $"{step.Position.Line} {step.ExampleLine?.ToString() ?? "-"} {step.Status}").ToArray());
    }

    [TestMethod]
    public void SlowPatternFailsTheStepAsInTheFramework()
    {
        StepMatch step = Match("Given " + _hostile, Suite(Registry(Sentence(_hostile), Pattern(Slow)))).Steps.Single();

        Assert.AreEqual((StepStatus.TimedOut, DiagnosticSeverity.Error), (step.Status, step.Severity));
        Assert.AreEqual(2, step.Definitions.Single().Line);
        Bindings<object> framework = new Bindings<object>().Define(Slow, (_, _) => 0, (_, _, _) => Task.CompletedTask);
        Assert.ThrowsExactly<System.Text.RegularExpressions.RegexMatchTimeoutException>(
            () => framework.Bind(FeatureReader.Parse("Feature: F\nScenario: S\nGiven " + _hostile)[0]));
    }

    [TestMethod]
    public void SlowPatternIsNotTriedForever()
    {
        string steps = string.Join('\n', Enumerable.Range(0, 40).Select(index => $"Given {_hostile}{index}"));
        Stopwatch watch = Stopwatch.StartNew();

        StepMatchResult result = Match(steps, Suite(Registry(Pattern(Slow))));

        Assert.IsLessThan(TimeSpan.FromSeconds(8), watch.Elapsed);
        Assert.AreEqual(StepPattern.MaxTimeouts, result.Steps.Count(step => step.Status == StepStatus.TimedOut));
        Assert.IsTrue(result.Steps.Skip(StepPattern.MaxTimeouts).All(step => step.Severity == DiagnosticSeverity.Warning));
    }

    [TestMethod]
    public void DocumentWithoutTreeHasNoSteps() => Assert.IsEmpty(MatchText("nothing", Loose()).Steps);

    [TestMethod]
    public void CancellationStopsTheComparison() => Assert.ThrowsExactly<OperationCanceledException>(
        () => new StepMatcher().Match(Document("Feature: F\nScenario: s\nGiven a"), new([Loose()]), false, new CancellationToken(true)));

    private static TargetBindings Suite(Registry registry) =>
        new("net10.0", [registry], ImmutableDictionary<string, Registry>.Empty.Add("LoginFeatureTests", registry));

    private static TargetBindings Loose(params Registry[] registries) =>
        new("net10.0", [.. registries], ImmutableDictionary<string, Registry>.Empty);

    private static Registry Registry(params StepDefinition[] definitions) => new(new("/p/A.cs", 1, 1), "W", true, [.. definitions]);

    private StepDefinition Sentence(string text) => Define(text, DefinitionForm.Sentence);

    private StepDefinition Pattern(string text) => Define(text, DefinitionForm.Pattern);

    private StepDefinition Define(
        string? text, DefinitionForm form, DefinitionStatus status = DefinitionStatus.Resolved, bool isConditional = false) => new(
        new DefinitionInfo
        {
            Position = new("/p/A.cs", ++line, 1),
            Form = form,
            Status = status,
            Text = text,
            IsConditional = isConditional,
        },
        form == DefinitionForm.Pattern && text is not null ? StepPattern.TryCreate(text) : null);

    private FeatureDocument Document(string text) =>
        new FeatureAnalyzer().Analyze("/p/Login.feature", text, 7, null, TestContext.CancellationToken);

    private StepMatchResult Match(string steps, params TargetBindings[] targets) =>
        MatchText("Feature: F\nScenario: s\n" + steps, targets);

    private StepMatchResult MatchText(string text, params TargetBindings[] targets)
    {
        StepMatchResult result = new StepMatcher().Match(Document(text), new([.. targets]), true, TestContext.CancellationToken);
        Assert.AreEqual(7, result.Version);
        Assert.IsTrue(result.IsPartial);
        return result;
    }
}
