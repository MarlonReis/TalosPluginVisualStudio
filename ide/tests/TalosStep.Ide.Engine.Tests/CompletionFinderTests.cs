using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Workspace;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>The sign \u2588 marks the cursor.</summary>
[TestClass]
public sealed class CompletionFinderTests
{
    private const string Declarations = "Rule,Scenario,Example,Scenario Outline,Scenario Template";
    private const string Steps = "Given,When,Then,And,But,*";
    private const string Outline = "Feature: F\nScenario Outline: s\nGiven a\n";

    private readonly EditorProject project = new();

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestCleanup]
    public void Cleanup() => project.Dispose();

    [TestMethod]
    [DataRow("\u2588", "# language: en,Feature,Business Need,Ability")]
    [DataRow("# l\u2588", "# language: en")]
    [DataRow("\n# l\u2588", "")]
    [DataRow("@Smoke\n\u2588", "Feature,Business Need,Ability")]
    [DataRow("Feature: F\n  \u2588", "Rule,Background,Scenario,Example,Scenario Outline,Scenario Template")]
    [DataRow("Feature: F\nsc\u2588", "Scenario,Scenario Outline,Scenario Template")]
    [DataRow("Feature: F\nScenario O\u2588", "Scenario Outline")]
    [DataRow("Feature: F\n@Smoke\n\u2588", Declarations)]
    [DataRow("Feature: F\nBackground:\n\u2588", Steps + "," + Declarations)]
    [DataRow("Feature: F\nScenario: s\n# text\n\u2588", Steps + "," + Declarations)]
    [DataRow("Feature: F\nScenario: s\nGiven a\n@Tag\n\u2588", Declarations)]
    [DataRow("Feature: F\nScenario: s\nGiven a\nRule: r\nB\u2588", "Background")]
    [DataRow("Feature: F\nScenario Outline: s\ne\u2588", "Example")]
    [DataRow(Outline + "e\u2588", "Example,Examples")]
    [DataRow(Outline + "@Tag\ne\u2588", "Example,Examples")]
    [DataRow(Outline + "Examples:\n| v |\n| 1 |\n\u2588", "Rule,Scenario,Example,Scenario Outline,Scenario Template,Examples,Scenarios")]
    [DataRow("Feature: F\nScenario: s\nGiven a\n\"\"\"\n\u2588\n\"\"\"", "")]
    [DataRow("Feature: F\nScenario: s\nGiven a\n\"\"\"\n\u2588", "")]
    [DataRow("Feature: F\nScenario: s\nGiven a\n\"\"\"\nx\n\"\"\"\nWh\u2588", "When")]
    [DataRow("Feature: F\nGiven \u2588", "")]
    public async Task KeywordsFitThePlace(string marked, string expected) =>
        Assert.AreEqual(expected, string.Join(',', (await FindAsync(marked)).Select(item => item.Label)));

    [TestMethod]
    [DataRow("Feature: F\nScenario: s\n  gi\u2588", "Feature: F\nScenario: s\n  Given ")]
    [DataRow("Fea\u2588", "Feature: ")]
    [DataRow("Fea\u2588: name", "Feature: name")]
    [DataRow("Fea\u2588:", "Feature:")]
    [DataRow("# \u2588", "# language: en")]
    public async Task KeywordIsInsertedWithItsSeparator(string marked, string expected) =>
        Assert.AreEqual(expected, Apply(marked, (await FindAsync(marked)).First()));

    /// <summary>Fails when the framework gets a keyword that the editor does not know.</summary>
    [TestMethod]
    public void KeywordsAreTheOnesOfTheDialect()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var headers = (ImmutableDictionary<string, TokenKind>)typeof(Dialect).GetField("_headers", hidden)!.GetValue(Dialect.English)!;
        var words = (ImmutableArray<string>)typeof(Dialect).GetField("_words", hidden)!.GetValue(null)!;

        CollectionAssert.AreEquivalent(headers.Select(item => (item.Key, item.Value)).ToArray(), Keywords.Headers.ToArray());
        CollectionAssert.AreEquivalent(words.Append("*").ToArray(), Keywords.Steps.ToArray());
    }

    [TestMethod]
    [DataRow("", "app last,I close the APP,I open the app,own,shared app")]
    [DataRow("the app", "I close the APP,I open the app")]
    [DataRow("  APP ", "app last,I close the APP,I open the app,shared app")]
    [DataRow("nothing", "")]
    public async Task StepsAreFoundByAnyPart(string typed, string expected)
    {
        project.WriteSuite(
            "Login",
            ".Define(\"I open the app\", (w, s) => w.Run(\"x\"))",
            ".Define(\"I close the APP\", (w, s) => { })",
            ".Define(System.Environment.MachineName, (w, s) => { })",
            ".Define(\"own\", (w, s) => { })",
            ".Define(\"app last\", (w, s) => { })");
        project.WriteSuite("Another", ".Define(\"shared app\", (w, s) => { })");

        IReadOnlyList<Completion> found = await FindAsync($"Feature: F\nScenario: s\nGiven {typed}\u2588");

        Assert.AreEqual(expected, string.Join(',', found.Select(item => item.Label)));
        Assert.IsTrue(found.All(item => item.Typed == typed.TrimStart() || typed.Length == 0));
    }

    [TestMethod]
    public async Task StepReplacesTheRestOfTheLineWithTheExactText()
    {
        project.WriteSuite("Login", ".Define(\"I open the \u00E9 \uD83D\uDE00\", (w, s) => w.Run(\"x\"))");
        const string marked = "Feature: F\nScenario: s\n  And  i OPEN\u2588 something";

        Completion item = (await FindAsync(marked)).Single();

        Assert.AreEqual("Feature: F\nScenario: s\n  And  I open the \u00E9 \uD83D\uDE00", Apply(marked, item));
        Assert.IsFalse(item.IsSnippet);
        Assert.AreEqual("LoginFeatureTests.cs:5 \u00B7 AppContext", item.Definition!.Summary);
        Assert.AreEqual("w.Run(\"x\")", item.Definition.Info.Command);
    }

    [TestMethod]
    [DataRow(true, "I submit {1} file", "I submit ${1:1} file")]
    [DataRow(false, @"I submit (\d+) file", "I submit ")]
    public async Task PatternBecomesFields(bool useSnippets, string label, string inserted)
    {
        project.WriteSuite("Login", @".Define<int>(@""I submit (\d+) file"", s => 1, (w, n, s) => { })");

        Completion item = (await FindAsync("Feature: F\nScenario: s\nGiven sub\u2588", useSnippets)).Single();

        Assert.AreEqual((label, inserted, useSnippets), (item.Label, item.NewText, item.IsSnippet));
    }

    [TestMethod]
    [DataRow(@"I submit (\d+) file", "I submit {1} file", "I submit ${1:1} file")]
    [DataRow(@"^(?<user>\w+) pays (?:US)?\$(\d+)\.(\d{2})$", "{user} pays ${1}.{11}", @"${1:text} pays \$${2:1}.${3:11}")]
    [DataRow(@"(?'who'[^""]+) is (on|off)", "{who} is {on}", "${1:text} is ${2:on}")]
    [DataRow(@"files? \{.*\}", "file {{text}}", @"file {${1:text}\}")]
    [DataRow(@"[A-Z]{3}-[0-9]+ [a-z]+?\s\\", "{AAA}-{1} {a} \\", @"${1:AAA}-${2:1} ${3:a} \\")]
    [DataRow(@"a*b+c{2}[\d]\D", "bcc{1}{x}", "bcc${1:1}${2:x}")]
    [DataRow(@"\d+", "{1}", "${1:1}")]
    [DataRow(@"a*?b??c", "c", "c")]
    [DataRow(@"[^]a]x", "{x}x", "${1:x}x")]
    [DataRow(@".{3}", "{xxx}", "${1:xxx}")]
    [DataRow(@"x([]\]a]|\)|(b))", "x{a}", "x${1:a}")]
    public void UsualPatternsAreUnderstood(string pattern, string label, string snippet)
    {
        StepSnippet result = StepSnippet.TryCreate(pattern, StepPattern.TryCreate(pattern)!)!;

        Assert.AreEqual((label, snippet), (result.Label, result.Snippet));
    }

    [TestMethod]
    [DataRow("I (?=wait)wait", "I ")]
    [DataRow("one|two", "")]
    [DataRow(@"a\bb", "a")]
    [DataRow("a^b", "a")]
    [DataRow("a$b", "a")]
    [DataRow("I see ((?=a)a)", "I see ")]
    [DataRow("files? now", "file")]
    [DataRow("^go+al [xyz]", "go")]
    [DataRow(@"say \(\w", "say (")]
    [DataRow(@"(\d) \1", "")]
    [DataRow("I [^a] do", "I ")]
    [DataRow("I pick [xy]", "I pick ")]
    public void ComplexPatternGivesItsLiteralStart(string pattern, string start)
    {
        bool isComplex = StepSnippet.TryCreate(pattern, StepPattern.TryCreate(pattern)!) is null;

        Assert.AreEqual(start, StepSnippet.LiteralStart(pattern));
        Assert.AreEqual(!pattern.StartsWith("files", StringComparison.Ordinal) && !pattern.StartsWith("say", StringComparison.Ordinal)
            && !pattern.Contains("[^a]", StringComparison.Ordinal), isComplex);
    }

    [TestMethod]
    public async Task ComplexPatternIsShownAsItIs()
    {
        project.WriteSuite("Login", ".Define<int>(\"I (?=wait)wait\", s => 1, (w, n, s) => { })");

        Completion item = (await FindAsync("Feature: F\nScenario: s\nGiven \u2588")).Single();

        Assert.AreEqual(("I (?=wait)wait", "I ", false), (item.Label, item.NewText, item.IsSnippet));
    }

    [TestMethod]
    [DataRow("Feature: F\n@\u2588", "@Fast,@group,@rule,@Smoke,@wip")]
    [DataRow("Feature: F\n@Smoke @S\u2588", "@Fast")]
    [DataRow("Feature: F\n@Smoke text\u2588", "")]
    [DataRow("@SM\u2588", "@Smoke")]
    public async Task KnownTagsAreSuggested(string marked, string expected)
    {
        project.Write("Other.feature", "@Smoke\nFeature: O\n@Fast @A-1\nScenario Outline: s\nGiven a\n@group\nExamples:\n| caseId |\n| x |\n@rule\nRule: r\n@wip @Smoke\nScenario: t\nGiven a");
        project.Write("Broken.feature", "nothing");

        Assert.AreEqual(expected, string.Join(',', (await FindAsync(marked)).Select(item => item.Label)));
    }

    [TestMethod]
    public async Task TagReplacesOnlyItself()
    {
        project.Write("Other.feature", "@Smoke\nFeature: O\nScenario: s\nGiven a");
        const string marked = "  @one @sm\u2588 @two";

        Assert.AreEqual("  @one @Smoke @two", Apply(marked, (await FindAsync(marked)).Single()));
    }

    [TestMethod]
    [DataRow("Given I fill 1\n  |\u2588 x", "| a\\|b | c |,| name |")]
    [DataRow("Given I fill 1\n| own |\nWhen I fill 2\n  | \u2588z |", "| a\\|b | c |,| name |,| own |")]
    [DataRow("Given unknown\n  |\u2588", "| free |")]
    [DataRow("Given I fill 1\n  | x |\n  |\u2588", "")]
    public async Task TableHeadersOfTheSameStepAreSuggested(string step, string expected)
    {
        project.WriteSuite("Login", @".Define<int>(@""I fill (\d)"", s => 1, (w, n, s) => { })");
        project.Write("Other.feature",
            "Feature: O\nBackground:\nGiven I fill 9\n| name |\n| x |\nScenario: s\nGiven I fill 2\n|a\\|b|  c |\nWhen I fill 3\n| a\\|b | c |\nThen unknown\n| free |\nThen last\nRule: r\nBackground:\nGiven I fill 5\n| a\\|b | c |");
        string marked = "Feature: F\nScenario: s\n" + step;

        IReadOnlyList<Completion> found = await FindAsync(marked);

        Assert.AreEqual(expected, string.Join(',', found.Select(item => item.Label)));
        if (expected.Length > 0)
        {
            StringAssert.EndsWith(Apply(marked, found[0]), "\n  " + found[0].Label);
        }
    }

    [TestMethod]
    [DataRow("Given <\u2588", "Given <v a.b>,Given <n>")]
    [DataRow("Given <A\u2588", "Given <v a.b>")]
    [DataRow("Given a\n\"\"\"\n<n\u2588o> x\n\"\"\"", "Given a\n\"\"\"\n<n> x\n\"\"\"")]
    public async Task ColumnsAreSuggestedInsideAPlaceholder(string step, string expected)
    {
        string start = "Feature: F\nScenario Outline: s\n";
        string end = "\nExamples:\n\n| v a.b | n |\n| 1 | 2 |\nExamples: b\n| n | |\nScenario Outline: other\nGiven a\nExamples:\n| z |";

        IReadOnlyList<Completion> found = await FindAsync(start + step + end);

        Assert.AreEqual(expected, string.Join(',', found.Select(item => Apply(start + step + end, item)[start.Length..^end.Length])));
    }

    [TestMethod]
    [DataRow("Feature: F\nScenario Outline: <\u2588\nGiven a\nExamples:\n| v |", "v")]
    [DataRow("Feature: F\nScenario Outline: s\nGiven a\n| t |\nWhen <\u2588\nExamples:\n| v |", "v")]
    [DataRow("Feature: F\nScenario: s\nGiven <\u2588\nScenario Outline: t\nExamples:\n| v |", "")]
    [DataRow("Feature: F\nScenario Outline: s\nGiven <\u2588\nExamples:\n| v", "")]
    public async Task ColumnsBelongToTheirOutline(string marked, string expected) =>
        Assert.AreEqual(expected, string.Join(',', (await FindAsync(marked)).Select(item => item.Label)));

    [TestMethod]
    public async Task TheSearchCanBeCanceled()
    {
        string path = project.Write("Login.feature", "Fea");
        ProjectSnapshot snapshot = await project.ReadAsync(Token);

        Assert.ThrowsExactly<OperationCanceledException>(
            () => CompletionFinder.Find(snapshot, snapshot.Find(path)!, new TextPosition(0, 3), true, new CancellationToken(canceled: true)));
    }

    [TestMethod]
    [DataRow("I open", "I open")]
    [DataRow("^I open$", "I open")]
    public void APatternWithoutValuesIsItsOwnStart(string pattern, string start) => Assert.AreEqual(start, StepSnippet.LiteralStart(pattern));

    private static string Apply(string marked, Completion item)
    {
        string text = EditorProject.ReadCursor(marked).Text;
        int start = EditorProject.OffsetOf(text, item.Range.Start);
        return string.Concat(text.AsSpan(0, start), item.NewText, text.AsSpan(EditorProject.OffsetOf(text, item.Range.End)));
    }

    private async Task<IReadOnlyList<Completion>> FindAsync(string marked, bool useSnippets = true)
    {
        (string text, TextPosition position) = EditorProject.ReadCursor(marked);
        string path = project.Write("Login.feature", text);
        ProjectSnapshot snapshot = await project.ReadAsync(Token);
        return CompletionFinder.Find(snapshot, snapshot.Find(path)!, position, useSnippets, Token);
    }
}
