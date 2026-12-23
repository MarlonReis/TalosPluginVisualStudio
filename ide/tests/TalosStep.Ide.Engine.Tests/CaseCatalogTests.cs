using System.Collections.Immutable;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class CaseCatalogTests
{
    private readonly CaseCatalog catalog = new();

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void CaseHasItsLinesAndTags()
    {
        CaseInfo item = catalog.List(Analyze(
            "/p/a.feature", "@All\nFeature: F\nRule: r\nScenario Outline: <x>\nGiven a\nExamples:\n| caseId | x |\n| A-1 | one |")).Single();

        Assert.AreEqual("A-1", item.Id);
        Assert.AreEqual("one", item.Title);
        Assert.AreEqual("r", item.Rule);
        CollectionAssert.AreEqual(new[] { "All" }, item.Tags.ToArray());
        Assert.AreEqual(4, item.Line);
        Assert.AreEqual(8, item.ExampleLine);
    }

    [TestMethod]
    public void PlainScenarioHasNoExampleLine() =>
        Assert.IsNull(catalog.List(Analyze("/p/a.feature", "Feature: F\nScenario: s\nGiven a")).Single().ExampleLine);

    [TestMethod]
    public void RepeatedIdInAnotherFileIsReportedInFileNameOrder()
    {
        const string outline = "Feature: F\nScenario Outline: s\nGiven a\nExamples:\n| caseId |\n| {0} |";
        ImmutableArray<DiagnosticInfo> result = catalog.FindDuplicates(
        [
            Analyze("/p/b.feature", string.Format(null, outline, "a-1")),
            Analyze("/z/a.feature", "Feature: F\n@A-1\nScenario: s\nGiven a"),
            Analyze("/p/c.feature", string.Format(null, outline, "A-2")),
        ]);

        DiagnosticInfo item = result.Single();
        Assert.AreEqual(new SourcePosition("/p/b.feature", 6, 1), item.Position);
        Assert.AreEqual(new SourcePosition("/z/a.feature", 3, 1), item.Related);
        Assert.AreEqual(DiagnosticCode.DuplicateCaseId, item.Code);
    }

    private FeatureDocument Analyze(string path, string text) =>
        new FeatureAnalyzer().Analyze(path, text, 1, null, TestContext.CancellationToken);
}
