using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Hover, outline, formatting and the search for the project.</summary>
[TestClass]
public sealed class EditorFeaturesTests
{
    private readonly EditorProject project = new();

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestCleanup]
    public void Cleanup() => project.Dispose();

    [TestMethod]
    [DataRow("Given I o\u2588pen", "I open")]
    [DataRow("Given I open\n\u2588When no", null)]
    [DataRow("Given I open\n\u2588", null)]
    public async Task HoverShowsTheDefinition(string step, string? expected)
    {
        project.WriteSuite("Login", ".Define(\"I open\", (w, s) => { })");
        (string text, TextPosition position) = EditorProject.ReadCursor("Feature: F\nScenario: s\n" + step);
        string path = project.Write("Login.feature", text);
        ProjectSnapshot snapshot = await project.ReadAsync(Token);

        Hover? hover = new HoverFinder(new StepMatcher()).Find(snapshot, snapshot.Find(path)!, position, Token);

        Assert.AreEqual(expected, hover?.Definitions.Single().Info.Text);
        Assert.AreEqual(expected is null ? null : "Given I open", hover is null ? null : EditorProject.TextIn(text, hover.Range));
    }

    [TestMethod]
    public void DefinitionIsNeverReadAsMarkdown()
    {
        DefinitionDetails details = Details("a ``` b", "{\r\n        Run();\r\n\r\n          More();\r\n    }");

        Assert.AreEqual(
            "````text\na ``` b\nS.cs, line 3\nContext: App\n````\n\n```csharp\n{\n    Run();\n\n      More();\n}\n```",
            details.Describe(useMarkdown: true));
        Assert.AreEqual("a ``` b\nS.cs, line 3\nContext: App\nRuns: Run()", Details("a ``` b", "Run()").Describe(useMarkdown: false));
        Assert.AreEqual("a\nS.cs, line 3\nContext: App", Details("a", null).Describe(useMarkdown: false));
        Assert.AreEqual("```text\na\nS.cs, line 3\nContext: App\n```", Details("a", null).Describe(useMarkdown: true));
        StringAssert.EndsWith(Details("a", new string('x', 700)).Describe(useMarkdown: false), "x\u2026");
        StringAssert.EndsWith(Details("a", new string('x', 600)).Describe(useMarkdown: false), " " + new string('x', 600));
    }

    [TestMethod]
    public void OutlineFollowsTheFeature()
    {
        const string text = "@T\nFeature: F\ntext\nBackground:\n  Given a\n\n@A\nScenario: s\n  Given a\nScenario Outline: o\n  Given a\n  Examples: e\n  | v |\n  | 1 |\n\nRule: r\n  Background: b\n    Given a\n  Example: x\n    Given a\nRule: q\n  Example: y\n    Given a\n\n";

        string outline = string.Join('\n', SymbolFinder.Find(Analyze(text)).SelectMany(symbol => Describe(symbol, 0)));

        Assert.AreEqual(
            """
            Feature F 1-22
             Background Background 3-4
             Scenario s 7-8
             Outline o 9-13
              Examples e 11-13
             Rule r 15-19
              Background b 16-17
              Scenario x 18-19
             Rule q 20-22
              Scenario y 21-22
            """.ReplaceLineEndings("\n"),
            outline);
        Assert.IsTrue(SymbolFinder.Find(Analyze("nothing")).IsEmpty);

        // The end of a group is the start of the next one, also when the first one is short.
        Symbol two = SymbolFinder.Find(Analyze("Feature: F\nScenario Outline: o\nGiven a\nExamples: a\nExamples: b\n| v |\n| 1 |")).Single().Children.Single();
        CollectionAssert.AreEqual(new[] { 3, 6 }, two.Children.Select(symbol => symbol.Range.End.Line).ToArray());

        Symbol feature = SymbolFinder.Find(Analyze("Feature: F\nScenario: a\nScenario: b\nGiven a")).Single();
        CollectionAssert.AreEqual(new[] { 1, 3 }, feature.Children.Select(symbol => symbol.Range.End.Line).ToArray());

        static IEnumerable<string> Describe(Symbol symbol, int depth) => symbol.Children
            .SelectMany(child => Describe(child, depth + 1))
            .Prepend($"{new string(' ', depth)}{symbol.Kind} {symbol.Name} {symbol.Range.Start.Line}-{symbol.Range.End.Line}");
    }

    [TestMethod]
    [DataRow("  |a|bb|\n |ccc|d |", "  | a   | bb |\n  | ccc | d  |")]
    [DataRow("| \u00E9\u00E9 | x |\n| \uD83D\uDE00 | yy |\n| abc | z |", "| \u00E9\u00E9  | x  |\n| \uD83D\uDE00   | yy |\n| abc | z  |")]
    [DataRow("|a\\|b|\\n|\n|\\\\|c|", "| a\\|b | \\n |\n| \\\\   | c  |")]
    [DataRow("|a|\n# |b|\n\n|ccc|", "| a   |\n# |b|\n\n| ccc |")]
    [DataRow("||a|\n|  |b|", "|  | a |\n|  | b |")]
    [DataRow("|a|\nGiven x\n|bbb|", "| a |\nGiven x\n| bbb |")]
    [DataRow("|a|b|\n|ccc|", "|a|b|\n|ccc|")]
    [DataRow("|a|\n|ccc|d", "|a|\n|ccc|d")]
    [DataRow("|a|\n|b|\\", "|a|\n|b|\\")]
    [DataRow("|a", "|a")]
    [DataRow("|", "|")]
    [DataRow("\"\"\"\n|a|\n|bbb|\n\"\"\"\n|c|", "\"\"\"\n|a|\n|bbb|\n\"\"\"\n| c |")]
    [DataRow("```\n|a|\n|bbb|", "```\n|a|\n|bbb|")]
    [DataRow("no table", "no table")]
    public void TablesAreAligned(string text, string expected)
    {
        foreach (string ending in new[] { "\n", "\r\n" })
        {
            string formatted = Format(text.Replace("\n", ending, StringComparison.Ordinal));

            Assert.AreEqual(expected.Replace("\n", ending, StringComparison.Ordinal), formatted);
            Assert.IsTrue(TableFormatter.Format(formatted).IsEmpty);
        }
    }

    [TestMethod]
    [DynamicData(nameof(FidelityTests.RepositoryFeatures), typeof(FidelityTests))]
    public void FormattingKeepsTheCases(string file)
    {
        string text = File.ReadAllText(Path.Combine(TestFolder.Repository, file));

        string formatted = Format(text);

        Assert.AreEqual(Cases(text), Cases(formatted));
        Assert.IsTrue(TableFormatter.Format(formatted).IsEmpty);

        // Only the column of an example can move.
        static string Cases(string value) => JsonSerializer.Serialize(Analyze(value).Cases.Select(item => item with { Example = null }));
    }

    [TestMethod]
    [DataRow("<Project><ItemGroup><PackageReference Include=\"TalosStep.Windows\" /></ItemGroup></Project>", true)]
    [DataRow("<Project><ItemGroup><PackageReference Include=\"TalosStepper\" /><Reference /></ItemGroup></Project>", false)]
    [DataRow("<Project><ItemGroup><ProjectReference Include=\"..\\Lib\\Lib.csproj\" /></ItemGroup></Project>", true)]
    [DataRow("<Project><ItemGroup><ProjectReference Include=\"../None/None.csproj\" /><ProjectReference Include=\"P.csproj\" /></ItemGroup></Project>", false)]
    [DataRow("<Project><ItemGroup><PackageReference Include=\"TalosStep\" /> <", true)]
    [DataRow("<!DOCTYPE x [<!ENTITY e \"TalosStep\">]><Project />", false)]
    public void ProjectIsFoundByItsReferences(string xml, bool isFound)
    {
        project.Folder.Write("Lib/Lib.csproj", "<Project><ItemGroup><ProjectReference Include=\"../../src/TalosStep/TalosStep.csproj\" /></ItemGroup></Project>");
        string file = project.Write("P.csproj", xml);

        Assert.AreEqual(isFound ? file : null, ProjectLocator.Find(project.Folder.PathOf("P/Sub/New/a.feature")));
    }

    [TestMethod]
    public void SharedReferencesCount()
    {
        string file = project.Write("P.csproj", "<Project />");
        Assert.IsNull(ProjectLocator.Find(project.Folder.PathOf("P/a.feature")));

        project.Folder.Write("Directory.Build.props", "<Project><ItemGroup><PackageReference Include=\"TalosStep\" /></ItemGroup></Project>");

        Assert.AreEqual(file, ProjectLocator.Find(project.Folder.PathOf("P/a.feature")));
        Assert.IsNull(ProjectLocator.Find(project.Folder.PathOf("a.feature")));
    }

    private static FeatureDocument Analyze(string text) =>
        new FeatureAnalyzer().Analyze("/p/a.feature", text, 1, null, CancellationToken.None);

    private static DefinitionDetails Details(string text, string? command) => new(
        new DefinitionInfo
        {
            Position = new SourcePosition("/p/S.cs", 3, 1),
            Form = DefinitionForm.Sentence,
            Status = DefinitionStatus.Resolved,
            Text = text,
            IsConditional = false,
            Command = command,
        },
        "App");

    private static string Format(string text) => TableFormatter.Format(text).Reverse().Aggregate(text, (current, edit) =>
        current[..EditorProject.OffsetOf(current, edit.Range.Start)] + edit.NewText + current[EditorProject.OffsetOf(current, edit.Range.End)..]);
}
