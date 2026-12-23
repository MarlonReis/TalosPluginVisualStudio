using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Every code has a text with the problem and a text without it.</summary>
[TestClass]
public sealed class ProblemFinderTests
{
    private const string Start = "Feature: F\n@A-1\nScenario: s\n";
    private const string Any = ".Define<int>(\".*\", s => 1, (w, n, s) => { })";

    private readonly EditorProject project = new();

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestCleanup]
    public void Cleanup() => project.Dispose();

    [TestMethod]
    [DataRow(Start + "Given a")]
    [DataRow("# language: en\n" + Start + "Given a")]
    [DataRow("Feature: F\nScenario Outline: s\nGiven <v>\nExamples:\n| caseId | v |\n| A-1 | <v> |\n| A-2 | b |")]
    [DataRow("Feature: F\nBackground:\nGiven a\nRule: r\n@A-1 @A-2\nExample: s\n* a")]
    public async Task ValidFeatureHasNoProblem(string text)
    {
        project.WriteSuite("Login", Any);

        Assert.AreEqual(string.Empty, await FindAsync(text));
    }

    [TestMethod]
    [DataRow(Start + "  Given: a  ", "TSG001 'Given: a'")]
    [DataRow(Start + "Given a\nnonsense", "TSG001 'nonsense'")]
    [DataRow(Start + "Given a\n@B-1\nScenario: empty", "TSG001 'Scenario: empty'")]
    [DataRow("Feature: only a name\n\n  ", "TSG001 'Feature: only a name'")]
    [DataRow("", "TSG001 ''")]
    [DataRow("# language: pt\n" + Start + "Given a", "TSG002 'pt'")]
    [DataRow("# language:\n" + Start + "Given a", "TSG002 '# language:'")]
    [DataRow(Start + "Given a\n@a-1\nScenario: t\nGiven a", "TSG005 '@a-1' < '@A-1'")]
    [DataRow("Feature: F\nScenario Outline: s\nGiven a\nExamples:\n| caseId |\n|  |", "TSG005 ''")]
    [DataRow("Feature: F\nScenario Outline: s\nGiven a\nExamples:\n| v | caseId |\n| 1 | A.. |\n# text\n\n| 2 | ../b |", "TSG006 'A..'\nTSG006 '../b'")]
    [DataRow("Feature: F\nScenario Outline: s\nGiven <no> it\nExamples:\n| caseId |\n| A |\n| B |", "TSG007 '<no>'")]
    [DataRow("Feature: F\nScenario Outline: <no>\nGiven a\nExamples:\n| caseId |\n| A |", "TSG007 '<no>'")]
    [DataRow("Feature: F\nScenario Outline: s\nGiven a\n\"\"\"\nx <no>\n\"\"\"\nExamples:\n| caseId |\n| A |", "TSG007 '<no>'")]
    [DataRow("Feature: F\nScenario Outline: s\nGiven a\n\"\"\"\n<no> x\n\"\"\"\nExamples:\n| caseId |\n| A |", "TSG007 '<no>'")]
    [DataRow("Feature: F\nScenario Outline: s\nGiven a\n#\n| <no> |\nExamples:\n| caseId |\n| A |", "TSG007 '<no>'")]
    [DataRow("Feature: F\nScenario Outline: s\nGiven a\nExamples:\n| caseId |\n| A-1 |\n| A_1 |", "TSG008 'A_1' < 'A-1'")]
    [DataRow(Start + "Given a\n@Smoke\n# text\n@A-1\n@More\nScenario: t\nGiven a", "TSG005 '@A-1' < '@A-1'")]
    public async Task ProblemHasItsCodeAndPlace(string text, string expected)
    {
        project.WriteSuite("Login", Any);

        Assert.AreEqual(expected, await FindAsync(text));
    }

    /// <summary>Scenario @IDE-003, as far as the engine goes.</summary>
    [TestMethod]
    [DataRow("\n")]
    [DataRow("\r\n")]
    public async Task SecondCaseIdOfTheExamplesIsUnderlined(string ending)
    {
        project.WriteSuite("Login", Any);
        string text = "Feature: \u00E9 \uD83D\uDE00\nScenario Outline: s\n  Given a\n  Examples:\n    | v | caseId |\n    | \uD83D\uDE00 | XML-002 |\n    | \u00E9 | XML-002 |"
            .Replace("\n", ending, StringComparison.Ordinal);
        string path = project.Write("Login.feature", text);

        ProjectSnapshot snapshot = await project.ReadAsync(Token);
        EditorProblem problem = Finder().Find(snapshot, snapshot.Find(path)!, Token).Single();

        Assert.AreEqual((ProblemCodes.CaseId, DiagnosticSeverity.Error), (problem.Code, problem.Severity));
        Assert.AreEqual(new TextRange(new TextPosition(6, 10), new TextPosition(6, 17)), problem.Range);
        Assert.AreEqual(new TextRange(new TextPosition(5, 11), new TextPosition(5, 18)), problem.Related.Single().Range);
    }

    [TestMethod]
    public async Task RowWithoutCaseIdColumnIsUnderlinedAsAWhole()
    {
        project.WriteSuite("Login", Any);

        Assert.AreEqual(
            "TSG005 '| 2 |' < '| 1 |'",
            await FindAsync("Feature: F\n@A-1\nScenario Outline: s\nGiven a\nExamples:\n| v |\n| 1 |\n| 2 |"));
    }

    [TestMethod]
    public async Task IdFromTheFileNameCanBeUnsafe()
    {
        string path = project.Write("Log in.feature", "Feature: F\nScenario: s\nGiven a");
        project.WriteSuite("Log_in", Any);

        ProjectSnapshot snapshot = await project.ReadAsync(Token);
        EditorProblem problem = Finder().Find(snapshot, snapshot.Find(path)!, Token).Single();

        Assert.AreEqual(ProblemCodes.UnsafeCaseId, problem.Code);
        StringAssert.Contains(problem.Message, "\"Log in-2-0\"");
        Assert.AreEqual(new TextPosition(1, 0), problem.Range.Start);
    }

    [TestMethod]
    public async Task IdsOfOtherFilesAreCompared()
    {
        foreach (string name in new[] { "Alpha", "Zeta" })
        {
            project.Write(name + ".feature", Start + "Given a");
            project.WriteSuite(name, Any);
        }

        project.WriteSuite("Login", Any);

        string found = await FindAsync(Start + "Given a", out EditorProblem[] problems);

        Assert.AreEqual("TSG005 '@A-1' < '@A-1'", found);
        StringAssert.Contains(problems[0].Message, "Alpha.feature, line 3");

        ProjectSnapshot snapshot = await project.ReadAsync(Token);
        EditorProblem first = Finder().Find(snapshot, snapshot.Find(project.Folder.PathOf("P/Alpha.feature"))!, Token).Single();
        Assert.AreEqual(2, first.Related.Length);
    }

    [TestMethod]
    public async Task FilesWithTheSameClassAreReported()
    {
        project.Write("Sub/Login.feature", "\nFeature: other\nScenario: s\nGiven a");
        project.WriteSuite("Login", Any);

        Assert.AreEqual("TSG008 'Feature: F' < 'Feature: other'", await FindAsync("Feature: F\n@A-1\nScenario: s\nGiven a"));
    }

    [TestMethod]
    public async Task StepWithoutDefinitionIsAnError()
    {
        project.WriteSuite("Login", ".Define(\"known\", (w, s) => { })");

        string found = await FindAsync(Start + "Given known\n  When   no\u00E9 \uD83D\uDE00  ", out EditorProblem[] problems);

        Assert.AreEqual("TSG003 'no\u00E9 \uD83D\uDE00'", found);
        Assert.AreEqual(DiagnosticSeverity.Error, problems.Single().Severity);
    }

    [TestMethod]
    public async Task StepWithoutDefinitionIsAWarningWhenTheIndexIsNotCertain()
    {
        project.WriteSuite("Login", ".Define(System.Environment.MachineName, (w, s) => { })");

        string found = await FindAsync(Start + "Given a", out EditorProblem[] problems);

        Assert.AreEqual("TSG003 'a'", found);
        Assert.AreEqual(DiagnosticSeverity.Warning, problems.Single().Severity);
        StringAssert.Contains(problems.Single().Message, "limit of the analysis");
    }

    [TestMethod]
    public async Task RowsOfAnOutlineAreListedOnce()
    {
        project.WriteSuite("Login", ".Define(\"v1\", (w, s) => { })");
        const string start = "Feature: F\nScenario Outline: s\nGiven <v>\nExamples:\n| caseId | v |\n| A1 | v1 |";

        string few = await FindAsync(start + "\n| A2 | v2 |", out EditorProblem[] one);
        string many = await FindAsync(start + string.Concat(Enumerable.Range(2, 7).Select(row => $"\n| A{row} | v{row} |")), out EditorProblem[] all);

        await FindAsync(start + string.Concat(Enumerable.Range(2, 5).Select(row => $"\n| A{row} | v{row} |")), out EditorProblem[] limit);
        StringAssert.EndsWith(limit.Single().Message, "Examples on line 7, 8, 9, 10, 11.");

        Assert.AreEqual("TSG003 '<v>'", few);
        Assert.AreEqual("TSG003 '<v>'", many);
        StringAssert.EndsWith(one.Single().Message, "\"v2\". Examples on line 7.");
        StringAssert.EndsWith(all.Single().Message, "Examples on line 7, 8, 9, 10, 11 and 2 more.");
    }

    [TestMethod]
    public async Task AmbiguousStepListsTheCandidates()
    {
        project.WriteSuite("Login", ".Define(\"add 1\", (w, s) => { })", ".DefineAsync(\"add 1\", (w, s, c) => null!)", ".Define(\"other\", (w, s) => { })");

        await FindAsync(Start + "Given add 1", out EditorProblem[] problems);

        EditorProblem problem = problems.Single();
        Assert.AreEqual((ProblemCodes.AmbiguousStep, DiagnosticSeverity.Error), (problem.Code, problem.Severity));
        CollectionAssert.AreEqual(
            new[] { "LoginFeatureTests.cs 4:13-19", "LoginFeatureTests.cs 5:13-24" },
            problem.Related.Select(item => $"{System.IO.Path.GetFileName(item.Path)} {item.Range.Start.Line}:{item.Range.Start.Character}-{item.Range.End.Character}").ToArray());
    }

    [TestMethod]
    public async Task SlowPatternIsExplained()
    {
        project.WriteSuite("Login", ".Define<int>(\"(a+)+$\", s => 1, (w, n, s) => { })");

        await FindAsync(Start + "Given " + new string('a', 60) + "!", out EditorProblem[] problems);

        Assert.AreEqual(ProblemCodes.UndefinedStep, problems.Single().Code);
        StringAssert.Contains(problems.Single().Message, "250 ms");
    }

    [TestMethod]
    public async Task UnusedDefinitionsAreReportedInTheirFile()
    {
        project.WriteSuite("Login", ".Define(\"used\", (w, s) => { })", ".Define(\"idle\", (w, s) => { })", ".DefineAsync(\"idle too\", (w, s, c) => null!)", ".Define<int>(\"(\", s => 1, (w, n, s) => { })");
        string feature = project.Write("Login.feature", Start + "Given used");
        project.Write("Unchanged.feature", "Feature: F\nScenario: s\nGiven a");
        project.WriteSuite("Unchanged", ".Define(\"a\", (w, s) => { })");
        UnusedDefinitions unused = new();
        AnalysisWorkspace workspace = AnalysisWorkspace.CreateDefault();

        ProjectSnapshot first = await workspace.ReadAsync(project.ProjectFile, Token);
        var found = unused.Find(first, Token)!.Single();
        workspace.Change([new DocumentChange { Path = feature, Version = 1, Text = Start + "Given idle" }]);
        string[] changed = await MessagesAsync();
        workspace.Change([new DocumentChange { Path = feature, Version = 2, Text = Start + "Given" }]);

        Assert.AreEqual("LoginFeatureTests.cs", System.IO.Path.GetFileName(found.Key));
        CollectionAssert.AreEqual(
            new[] { "TSG009 Information 5:13-19", "TSG009 Information 6:13-24" },
            found.Value.Select(item => $"{item.Code} {item.Severity} {item.Range.Start.Line}:{item.Range.Start.Character}-{item.Range.End.Character}").ToArray());
        CollectionAssert.AreEqual(
            new[] { "No step of this project uses \"used\".", "No step of this project uses \"idle too\"." }, changed);
        Assert.IsNull(unused.Find(await workspace.ReadAsync(project.ProjectFile, Token), Token));

        async Task<string[]> MessagesAsync() =>
            [.. unused.Find(await workspace.ReadAsync(project.ProjectFile, Token), Token)!.Values.Single().Select(item => item.Message)];
    }

    [TestMethod]
    public async Task UsedDefinitionIsNotReported()
    {
        project.WriteSuite("Login", Any);
        project.Write("Login.feature", Start + "Given a");

        ProjectSnapshot snapshot = await project.ReadAsync(Token);
        Assert.IsTrue(new UnusedDefinitions().Find(snapshot, Token)!.IsEmpty);
        Assert.Throws<OperationCanceledException>(() => new UnusedDefinitions().Find(snapshot, new System.Threading.CancellationToken(true)));
    }

    private static ProblemFinder Finder() => new(new StepMatcher(), new CaseCatalog());

    private Task<string> FindAsync(string text) => FindAsync(text, out _);

    /// <summary>Gives one line for each problem: the code, the underlined text and the text of the first related place.</summary>
    private Task<string> FindAsync(string text, out EditorProblem[] problems)
    {
        string path = project.Write("Login.feature", text);
        ProjectSnapshot snapshot = project.ReadAsync(Token).GetAwaiter().GetResult();
        problems = [.. Finder().Find(snapshot, snapshot.Find(path)!, Token)];
        return Task.FromResult(string.Join('\n', problems.Select(item =>
            $"{item.Code} '{EditorProject.TextIn(text, item.Range)}'"
            + (item.Related.IsEmpty ? string.Empty
                : $" < '{EditorProject.TextIn(System.IO.File.ReadAllText(item.Related[0].Path), item.Related[0].Range)}'"))));
    }
}
