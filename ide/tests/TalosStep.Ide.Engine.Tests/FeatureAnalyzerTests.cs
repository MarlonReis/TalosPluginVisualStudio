using System;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class FeatureAnalyzerTests
{
    private const string Valid = "Feature: F\n@A-1\nScenario: S\nGiven a";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void ValidFileHasTreeAndCases()
    {
        FeatureDocument document = Analyze(Valid);

        Assert.IsTrue(document.IsValid);
        Assert.AreSame(document.Tree, document.LastValidTree);
        Assert.AreEqual("A-1", document.Cases.Single().Id);
        Assert.AreEqual(Valid, document.Text);
    }

    [TestMethod]
    public void SyntaxErrorAndRepeatedIdAreBothReported()
    {
        FeatureDocument document = Analyze(
            """
            Feature: F
            @A-1
            Scenario: first
              Given a
            @A-1
            Scenario: second
              Given a
            Scenario: broken
              Given b
              | x | y
            """);

        AssertDiagnostics(document, "6:DuplicateCaseId", "10:Syntax");
        Assert.AreEqual(3, document.Diagnostics[0].Related!.Line);
        Assert.AreEqual("Blank or duplicate case ID.", document.Diagnostics[0].Message);
    }

    [TestMethod]
    public void RepeatedIdOfABrokenScenarioIsReported()
    {
        FeatureDocument document = Analyze("Feature: F\n@A-1\nScenario: a\nGiven a\n@a-1\nScenario: b\nGiven: b");

        AssertDiagnostics(document, "6:DuplicateCaseId", "7:Syntax");
        Assert.AreEqual("A-1", document.Cases.Single().Id);
    }

    [TestMethod]
    [DataRow("stray text", "Unexpected content.")]
    [DataRow("\"", "Unexpected content.")]
    [DataRow("\"\" a", "Unexpected content.")]
    [DataRow("`", "Unexpected content.")]
    [DataRow("`` a", "Unexpected content.")]
    [DataRow("```\nx\n```\n```\ny\n```", "Unexpected Doc String.")]
    [DataRow("| a |\nGiven b\n\"\"\"\nx\n\"\"\"\n| c |", "Unexpected table.")]
    [DataRow("| a |\n| b | c |", "Inconsistent step table.")]
    [DataRow("| a |\n\"\"\"\nx\n\"\"\"", "Unexpected Doc String.")]
    [DataRow("| a", "Incomplete table row.")]
    [DataRow("| a\n| b |\n| c | d |", "Incomplete table row.")]
    [DataRow("\"\"\"\nnever closed", "Unterminated Doc String.")]
    [DataRow("# language: en", "The language directive must be the first line of the file.")]
    [DataRow("@", "Invalid tag.")]
    [DataRow("Background:\nGiven z", "Misplaced or duplicate background.")]
    [DataRow("Examples:\n| a |\n| b |", "Examples require a scenario outline.")]
    [DataRow("Feature: again", "A document can contain only one feature.")]
    public void OneMistakeGivesOneDiagnosticAndKeepsTheOtherScenarios(string mistake, string message)
    {
        FeatureDocument document = Analyze(
            $"Feature: F\n@A-1\nScenario: a\nGiven a\n@A-2\nScenario: b\nGiven a\n{mistake}\n@A-3\nScenario: c\nGiven a");

        Assert.AreEqual(message, document.Diagnostics.Single().Message);
        Assert.IsTrue(document.Cases.Any(item => item.Id == "A-1"));
        Assert.IsNotNull(document.Tree);
    }

    [TestMethod]
    public void EveryBrokenScenarioIsReported()
    {
        FeatureDocument document = Analyze(
            "Feature: F\nScenario: a\nGiven: a\nScenario: b\nGiven b\n| x\nRule: r\nScenario: c\nScenario: d\nGiven d");

        AssertDiagnostics(document, "3:Syntax", "6:Syntax", "8:Structure");
        Assert.AreEqual("d", document.Cases.Single().Title);
        Assert.AreEqual("r", document.Cases.Single().Rule);
    }

    [TestMethod]
    public void AMistakeRightAfterABrokenScenarioIsReported()
    {
        FeatureDocument document = Analyze("Feature: F\nScenario: a\nGiven a\nstray text\n@\nScenario: b\nGiven b");

        AssertDiagnostics(document, "4:Syntax", "5:Syntax");
    }

    /// <summary>A mistake belongs to one scenario, also when the scenario before it has no step.</summary>
    [TestMethod]
    public void AMistakeDoesNotReachTheScenarioBefore()
    {
        FeatureDocument document = Analyze("Feature: F\n@A-1\nScenario: a\nScenario: b\nGiven b\nstray text");

        AssertDiagnostics(document, "3:Structure", "6:Syntax");
    }

    [TestMethod]
    public void MissingColumnIsReportedOnceForAllRows()
    {
        FeatureDocument document = Analyze(
            "Feature: F\nRule: r\nScenario Outline: o\nGiven <x>\nExamples:\n| y |\n| 1 |\n| 2 |");

        Assert.AreEqual("Missing example column x.", document.Diagnostics.Single().Message);
        AssertDiagnostics(document, "4:Example");
    }

    [TestMethod]
    public void OutlineRowsAreCheckedOneByOne()
    {
        FeatureDocument document = Analyze(
            "Feature: F\nScenario Outline: o\nGiven <x>\nExamples:\n| caseId | x |\n| A-1 | 1 |\n| A-1 | 2 |\n| | 3 |\n| A-2 | 4 |");

        AssertDiagnostics(document, "7:DuplicateCaseId", "8:BlankCaseId");
        CollectionAssert.AreEqual(new[] { "A-1", "A-2" }, document.Cases.Select(item => item.Id).ToArray());
    }

    [TestMethod]
    public void BrokenHeaderOfExamplesDoesNotCauseOtherProblems()
    {
        FeatureDocument document = Analyze(
            "Feature: F\n@A-1\nScenario Outline: o\nGiven <x>\nExamples:\n| x\n| 1 |\n| 2 |\nScenario: s\nGiven a");

        AssertDiagnostics(document, "6:Syntax");
        Assert.AreEqual("s", document.Cases.Single().Title);
    }

    [TestMethod]
    public void BrokenRowOfExamplesHidesTheOutline()
    {
        FeatureDocument document = Analyze(
            "Feature: F\nScenario Outline: o\nGiven <z>\nExamples:\n| x |\n| 1\n| 2 |\nScenario: s\nGiven a");

        AssertDiagnostics(document, "6:Syntax");
        Assert.AreEqual("s", document.Cases.Single().Title);
    }

    [TestMethod]
    [DataRow("Feature: F\nBackground:\nGiven: x\nScenario: a\nGiven a\nRule: r\nScenario: b\nGiven b", 0)]
    [DataRow("Feature: F\nScenario: a\nGiven a\nRule: r\nBackground:\nGiven: x\nScenario: b\nGiven b", 1)]
    [DataRow("Feature: F\nBackground:\nGiven x\nScenario: a\nGiven a\nRule: r\nBackground:\nGiven y\nScenario: b\nGiven: b\nGiven c", 1)]
    public void BrokenBackgroundHidesTheCasesThatUseIt(string text, int cases)
    {
        FeatureDocument document = Analyze(text);

        Assert.AreEqual(DiagnosticCode.Syntax, document.Diagnostics.Single().Code);
        Assert.HasCount(cases, document.Cases);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("Given a")]
    [DataRow("Scenario: a\nGiven a")]
    [DataRow("Feature: F")]
    [DataRow("Feature: F\n")]
    [DataRow("Feature: F\nBackground:\nGiven a")]
    [DataRow("\"\"\"")]
    public void HopelessTextGivesOneDiagnostic(string text)
    {
        FeatureDocument document = Analyze(text);

        Assert.HasCount(1, document.Diagnostics);
        Assert.IsNull(document.Tree);
        Assert.IsEmpty(document.Cases);
    }

    [TestMethod]
    [DataRow(Valid + "\n@late")]
    [DataRow(Valid + "\n@late\n\n")]
    public void TagsAtTheEndAreReportedOnce(string text)
    {
        FeatureDocument document = Analyze(text);

        Assert.AreEqual("Incomplete feature document.", document.Diagnostics.Single().Message);
        Assert.AreEqual("A-1", document.Cases.Single().Id);
    }

    [TestMethod]
    public void UnsupportedLanguageHidesTheProblemsThatItCauses()
    {
        FeatureDocument document = Analyze("# language: pt\nFeature: F\nScenario: a\nDado a\nGiven a");

        StringAssert.Contains(document.Diagnostics.Single().Message, "Unsupported dialect 'pt'");
        Assert.IsEmpty(document.Cases);
    }

    [TestMethod]
    public void LineBeforeTheFeatureIsReported()
    {
        FeatureDocument document = Analyze("| a |\n" + Valid);

        AssertDiagnostics(document, "1:Syntax");
        Assert.AreEqual("A-1", document.Cases.Single().Id);
    }

    /// <summary>Without the wrong line, the tags have no scenario. The parser says so at the same line.</summary>
    [TestMethod]
    public void OneLineIsReportedOnce() => AssertDiagnostics(Analyze("Feature: F\n@a\nnonsense"), "3:Syntax");

    [TestMethod]
    public void TheLineAfterADamagedScenarioIsReportedToo() =>
        AssertDiagnostics(Analyze("Feature: F\n@x y\nScenario: a\nGiven a\n@x y\nScenario: b\nGiven b"), "2:Syntax", "5:Syntax");

    [TestMethod]
    public void UselessTextStopsAtTheLimit()
    {
        string text = "Feature: F\n" + string.Concat(Enumerable.Repeat("Scenario: a\nGiven: x\n", FeatureRecovery.MaxAttempts + 5));

        FeatureDocument document = Analyze(text);

        Assert.HasCount(FeatureRecovery.MaxAttempts, document.Diagnostics);
        Assert.IsNull(document.Tree);
    }

    [TestMethod]
    public void LastValidTreeSurvivesSyntaxErrors()
    {
        FeatureDocument valid = Analyze(Valid);
        FeatureDocument broken = Analyze(Valid + "\nGiven: x", valid);
        FeatureDocument hopeless = Analyze("Gi", broken);

        Assert.AreSame(valid.Tree, broken.LastValidTree);
        Assert.AreSame(valid.Tree, hopeless.LastValidTree);
    }

    [TestMethod]
    public void FirstBrokenVersionOffersItsOwnTree()
    {
        FeatureDocument document = Analyze(Valid + "\nGiven: x");

        Assert.IsNotNull(document.Tree);
        Assert.AreSame(document.Tree, document.LastValidTree);
    }

    [TestMethod]
    public void TreeWithoutSyntaxErrorsReplacesTheLastValidOne()
    {
        FeatureDocument document = Analyze("Feature: F\nScenario: empty", Analyze(Valid));

        AssertDiagnostics(document, "2:Structure");
        Assert.AreSame(document.Tree, document.LastValidTree);
    }

    [TestMethod]
    public void PositionCoversTheLine()
    {
        FeatureDocument document = Analyze("Feature: F\r\nScenario: a\r\n  Given: x  \r\n");

        DiagnosticInfo item = document.Diagnostics.Single();
        Assert.AreEqual(3, item.Position.Column);
        Assert.AreEqual(11, item.EndColumn);
        Assert.AreEqual(DiagnosticSeverity.Error, item.Severity);
        Assert.AreEqual("/work/a (1).feature", item.Position.Path);
    }

    [TestMethod]
    public void CancellationStopsTheAnalysis()
    {
        CancellationToken canceled = new(canceled: true);

        Assert.ThrowsExactly<OperationCanceledException>(
            () => new FeatureAnalyzer().Analyze("/a.feature", Valid, 1, null, canceled));
        Assert.ThrowsExactly<OperationCanceledException>(
            () => new FeatureRecovery("/a.feature", new("a.feature", Valid), canceled).Run(1, null));
        Assert.ThrowsExactly<OperationCanceledException>(
            () => new FeatureRecovery("/a.feature", new("a.feature", "nothing"), canceled).Run(1, null));
        FeatureDocument whole = new FeatureAnalyzer().Analyze("/a.feature", Valid, 1, null, TestContext.CancellationToken);
        Assert.ThrowsExactly<OperationCanceledException>(
            () => new FeatureRecovery("/a.feature", new("a.feature", Valid), canceled).CheckScenarios(whole.Tree!));
    }

    private static void AssertDiagnostics(FeatureDocument document, params string[] expected) => Assert.AreEqual(
        string.Join(' ', expected),
        string.Join(' ', document.Diagnostics.Select(item => $"{item.Position.Line}:{item.Code}")));

    private FeatureDocument Analyze(string text, FeatureDocument? previous = null) =>
        new FeatureAnalyzer().Analyze("/work/a (1).feature", text, 1, previous, TestContext.CancellationToken);
}
