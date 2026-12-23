using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Editing;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Navigation;
using TalosStep.Ide.Engine.Results;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Usages of definitions and the rename of sentences.</summary>
[TestClass]
public sealed class NavigationTests
{
    private const string Usings = "using TalosStep.Gherkin;\n";

    private readonly CodeProject project = new();
    private readonly StepMatcher matcher = new();

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestCleanup]
    public void Cleanup() => project.Dispose();

    [TestMethod]
    public async Task UsagesAreSeparatedByFeatureAndCase()
    {
        string steps = project.Write(
            "S.cs", Usings + "static class S\n{\n    static Bindings<int> Make() => new Bindings<int>()\n        .Define(\"ready\", (w, s) =>\n        {\n        })\n        .Define(@\"add \\d+\", (m, s) => 0, (w, v, t) => null!)\n        .Define(\"add 2\", (w, s) => { });\n}");
        string first = project.Write(
            "A.feature", "Feature: First\nBackground:\n  Given ready\n@A-1\nScenario Outline: rows <n>\n  When add <n>\n  And ready\nExamples:\n| caseId | n |\n| A-1 | 1 |\n| A-2 | 2 |\n@A-3\nScenario: plain\n  When add 1");
        string second = project.Write("B.feature", "Feature: Second\n@B-1\nScenario: s\nGiven ready");
        ProjectSnapshot snapshot = await project.ReadAsync(Token);
        UsageFinder finder = new(matcher, new FixedResults());

        UsageListResult result = finder.List(snapshot, steps, Token);

        Assert.IsTrue(result.IsPartial);
        Assert.AreEqual(new SourcePosition(steps, 5, 10), result.Definitions[0].Definition.Position);
        Assert.AreEqual(new SourcePosition(steps, 7, 11), result.Definitions[0].End);
        Assert.AreEqual("int", result.Definitions[0].ContextType);
        CollectionAssert.AreEqual(
            new[] { "First A-1 rows 1 10: 3 7", "First A-2 rows 2 11: 3 7", "First A-3 plain 13: 3", "Second B-1 s 3: 4" },
            result.Definitions[0].Cases.Select(Describe).ToArray());
        CollectionAssert.AreEqual(
            new[] { "First A-1 rows 1 10: 6", "First A-2 rows 2 11: 6!", "First A-3 plain 13: 14" }, result.Definitions[1].Cases.Select(Describe).ToArray());
        CollectionAssert.AreEqual(new[] { "First A-2 rows 2 11: 6!" }, result.Definitions[2].Cases.Select(Describe).ToArray());
        Assert.AreEqual(first, result.Definitions[0].Cases[0].FeaturePath);
        Assert.AreEqual(new CaseResult(CaseOutcome.Failed, 1200), result.Definitions[0].Cases[1].Result);
        Assert.IsNull(result.Definitions[0].Cases[0].Result);
        CollectionAssert.AreEqual(
            new[] { "ready", "ready", "ready" },
            finder.FindSteps(snapshot, [result.Definitions[0].Definition.Position, result.Definitions[0].Definition.Position], Token)
                .Select(place => EditorProject.TextIn(File.ReadAllText(place.Path), place.Range)).ToArray());
        CollectionAssert.AreEqual(
            new[] { new CaseResultInfo("A-1", 5, null), new CaseResultInfo("A-2", 5, new CaseResult(CaseOutcome.Failed, 1200)), new CaseResultInfo("A-3", 13, null) },
            finder.ListResults(snapshot, snapshot.Find(first)!).Cases.ToArray());
        Assert.IsTrue(new UsageFinder(matcher, new NoCaseResults()).ListResults(snapshot, snapshot.Find(second)!).Cases.All(item => item.Result is null));
        Assert.AreEqual(0, finder.List(snapshot, first, Token).Definitions.Count);

        // MSBuild gave the files, and then a feature has an error.
        ProjectSnapshot complete = snapshot with { IsPartial = false };
        Assert.IsFalse(finder.List(complete, steps, Token).IsPartial);
        project.Write("B.feature", "broken");
        complete = await project.ReadAsync(Token) with { IsPartial = false };
        Assert.IsTrue(finder.List(complete, steps, Token).IsPartial);
    }

    [TestMethod]
    public async Task OnlyAChangedFeatureIsComparedAgain()
    {
        CallbackMatcher counter = new();
        int calls = 0;
        counter.Called = () => calls++;
        UsageFinder finder = new(counter, new NoCaseResults());
        string steps = project.Write("S.cs", Usings + "static class S { static Bindings<int> Make() => new Bindings<int>().Define(\"ready\", (w, s) => { }); }");
        project.Write("A.feature", "Feature: A\nScenario: s\nGiven ready");
        project.Write("B.feature", "Feature: B\nScenario: s\nGiven ready");
        finder.List(await project.ReadAsync(Token), steps, Token);
        finder.List(await project.ReadAsync(Token), steps, Token);
        Assert.AreEqual(2, calls);

        project.Write("B.feature", "Feature: B\nScenario: s\nGiven other");
        UsageListResult result = finder.List(await project.ReadAsync(Token), steps, Token);

        Assert.AreEqual(3, calls);
        Assert.AreEqual(1, result.Definitions.Single().Cases.Count);
    }

    /// <summary>The count must be the one that <see cref="IStepMatcher"/> gives for each case alone, in the features of the repository.</summary>
    [TestMethod]
    public async Task CountsAreTheOnesOfTheMatcher()
    {
        foreach (string file in Directory.EnumerateFiles(Path.Combine(TestFolder.Repository, "support"), "*.feature"))
        {
            project.Write(Path.GetFileName(file), await File.ReadAllTextAsync(file, Token));
        }

        foreach (string file in Directory.EnumerateFiles(Path.Combine(TestFolder.Repository, "tests", "TalosStep.Windows.Tests"), "*.cs"))
        {
            project.Write(Path.GetFileName(file), await File.ReadAllTextAsync(file, Token));
        }

        ProjectSnapshot snapshot = await project.ReadAsync(Token);
        Dictionary<SourcePosition, int> expected = snapshot.Documents
            .SelectMany(document => document.Cases.SelectMany(item => matcher
                .Match(document with { Cases = [item] }, snapshot.Bindings, snapshot.IsPartial, Token).Steps
                .SelectMany(step => step.Definitions)
                .Distinct()))
            .CountBy(position => position)
            .ToDictionary();
        UsageFinder finder = new(matcher, new NoCaseResults());

        Dictionary<SourcePosition, int> actual = expected.Keys.Select(position => position.Path).Distinct()
            .SelectMany(path => finder.List(snapshot, path, Token).Definitions)
            .Where(item => item.Cases.Count > 0)
            .ToDictionary(item => item.Definition.Position, item => item.Cases.Count);

        Assert.AreEqual(4, snapshot.Documents.Length);
        Assert.IsTrue(expected.Count > 10, $"Only {expected.Count} definitions are used.");
        CollectionAssert.AreEquivalent(expected.ToArray(), actual.ToArray());
        TestContext.WriteLine($"{expected.Count} definitions, {expected.Values.Sum()} uses by cases.");
    }

    [TestMethod]
    [DataRow("\"old text\"", "\"it's \\\"new\\\"\"")]
    [DataRow("@\"old text\"", "@\"it's \"\"new\"\"\"")]
    public async Task RenameChangesTheDefinitionAndItsSteps(string literal, string expected)
    {
        string code = $"static class AFeatureTests {{ static object Bind(ScenarioCase item) => new Bindings<int>().Define(sentence: {literal}, execute: (w, s) => {{ }}).Bind(item); }}";
        string steps = project.Write("S.cs", Usings + code);
        string feature = project.Write("A.feature", "Feature: A\r\nBackground:\r\n  Given old text\r\nScenario: s\r\n  Then   old text  \r\n  And old texts\r\nScenario: t\r\n  * old text");
        project.Write("B.feature", "Feature: B\nScenario: s\nGiven nothing");
        SourcePosition definition = await DefinitionAsync(steps);

        SentenceRename result = await RenameAsync(definition, "it's \"new\"");
        foreach (FileChange change in result.Files)
        {
            project.Apply(change);
        }

        Assert.AreEqual(RenameRefusal.None, result.Refusal);
        CollectionAssert.AreEqual(new[] { steps, feature }, result.Files.Select(file => file.Path).ToArray());
        Assert.AreEqual(Usings + code.Replace(literal, expected, StringComparison.Ordinal), await File.ReadAllTextAsync(steps, Token));
        Assert.AreEqual(
            "Feature: A\r\nBackground:\r\n  Given it's \"new\"\r\nScenario: s\r\n  Then   it's \"new\"  \r\n  And old texts\r\nScenario: t\r\n  * it's \"new\"",
            await File.ReadAllTextAsync(feature, Token));
        project.Compile();
    }

    [TestMethod]
    [DataRow(".Define(\"old\", (w, s) => { })", "Given old", "old", RenameRefusal.None)]
    [DataRow(".Define(\"old\", (w, s) => { })", "Given old", null, RenameRefusal.None)]
    [DataRow(".Define(\"old\", (w, s) => { })", "Given other", null, RenameRefusal.None)]
    [DataRow(".Define(\"old\", (w, s) => 0, (w, v, t) => null!)", "Given old", "new", RenameRefusal.Pattern)]
    [DataRow(".Define(\"ol\" + \"d\", (w, s) => { })", "Given old", "new", RenameRefusal.NotLiteral)]
    [DataRow(".Define(\"old\", (w, s) => { }).Define(\"o.*\", (w, s) => 0, (w, v, t) => null!)", "Given old", "new", RenameRefusal.Ambiguous)]
    [DataRow(".Define(\"old\", (w, s) => { })", "broken", "new", RenameRefusal.InvalidFeature)]
    [DataRow(".Define(\"old\", (w, s) => { })", "Given <x>\nExamples:\n| x |\n| old |", "new", RenameRefusal.Placeholder)]
    [DataRow(".Define(\"old\", (w, s) => { }).Define(\"n.*\", (w, s) => 0, (w, v, t) => null!)", "Given old", "new", RenameRefusal.AlreadyDefined)]
    [DataRow(".Define(\"old\", (w, s) => { })", "Given old", "", RenameRefusal.InvalidText)]
    [DataRow(".Define(\"old\", (w, s) => { })", "Given old", " new", RenameRefusal.InvalidText)]
    [DataRow(".Define(\"old\", (w, s) => { })", "Given old", "a\nb", RenameRefusal.InvalidText)]
    [DataRow(".Define(\"old\", (w, s) => { })", "Given old", "a\u2028b", RenameRefusal.InvalidText)]
    [DataRow(".Define(\"old\", (w, s) => { })", "Given old", "a <b>", RenameRefusal.InvalidText)]
    public async Task UnsafeRenameIsRefused(string definitions, string steps, string? newText, RenameRefusal expected)
    {
        string path = project.Write("S.cs", Usings + $"static class AFeatureTests {{ static object Bind(ScenarioCase item) => new Bindings<int>(){definitions}.Bind(item); }}");
        project.Write("A.feature", $"Feature: A\n{(steps.Contains('<', StringComparison.Ordinal) ? "Scenario Outline" : "Scenario")}: s\n{steps}");

        SentenceRename result = await RenameAsync(await DefinitionAsync(path), newText);

        Assert.AreEqual((expected, 0), (result.Refusal, result.Files.Length));
    }

    [TestMethod]
    public async Task UncertainRenameIsRefused()
    {
        string path = project.Write("S.cs", Usings + "static class S { static Bindings<int> Make() => new Bindings<int>().Define(\"old\", (w, s) => { }); }");
        project.Write("A.feature", "Feature: A\nScenario: s\nGiven old");
        SourcePosition definition = await DefinitionAsync(path);
        Assert.AreEqual(RenameRefusal.UncertainAssociation, (await RenameAsync(definition, "new")).Refusal);
        Assert.AreEqual(RenameRefusal.NotFound, (await RenameAsync(definition with { Line = 1 }, "new")).Refusal);

        project.Write("S.cs", Usings + "static class S { static void Add(Bindings<int> b) { if (b is null) b!.Define(\"old\", (w, s) => { }); } }");
        Assert.AreEqual(RenameRefusal.UncertainAssociation, (await RenameAsync(await DefinitionAsync(path), "new")).Refusal);
    }

    [TestMethod]
    public async Task TheSameSentenceMayExistInAnotherSuite()
    {
        string path = project.Write("S.cs", Usings
            + "static class AFeatureTests { static object Bind(ScenarioCase item) => new Bindings<int>().Define(\"old\", (w, s) => { }).Bind(item); }\n"
            + "static class BFeatureTests { static object Bind(ScenarioCase item) => new Bindings<int>().Define(\"new\", (w, s) => { }).Bind(item); }");
        project.Write("A.feature", "Feature: A\nScenario: s\nGiven old");

        Assert.AreEqual(RenameRefusal.None, (await RenameAsync(await DefinitionAsync(path), "new")).Refusal);
    }

    private static string Describe(CaseUsage item) =>
        $"{item.FeatureName} {item.CaseId} {item.Title} {item.Line}: {string.Join(' ', item.Steps.Select(step => step.Position.Line + (step.IsAmbiguous ? "!" : "")))}";

    private async Task<SourcePosition> DefinitionAsync(string path) =>
        (await project.ReadAsync(Token)).Bindings.Targets.Single().Registries.SelectMany(registry => registry.Info.Definitions)
            .Select(definition => definition.Position).Where(position => position.Path == path).MinBy(position => (position.Line, position.Column))!;

    private async Task<SentenceRename> RenameAsync(SourcePosition definition, string? newText) =>
        new SentenceRenamer(matcher).Rename(await project.ReadAsync(Token), definition, newText, Token);

    private sealed class FixedResults : ICaseResults
    {
        public Func<FeatureDocument, string, CaseResult?> Open(ProjectSnapshot project) => (_, caseId) => caseId == "A-2" ? new CaseResult(CaseOutcome.Failed, 1200) : null;
    }
}
