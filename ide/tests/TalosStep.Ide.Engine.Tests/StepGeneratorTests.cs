using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Editing;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Compares the whole file before and after, and compiles the result against the packages of the repository.</summary>
[TestClass]
public sealed class StepGeneratorTests
{
    private const string Usings = "using System;\nusing System.Globalization;\nusing System.Threading.Tasks;\nusing TalosStep.Gherkin;\nnamespace App;\n";
    private const string Audit = "Feature: Audit\n@IDE-004\nScenario: s\nGiven the application is open\nThen the audit log has 1 entry\n";
    private const string New = ".Define(\"the audit log has 1 entry\", (context, step) => throw new NotImplementedException(\"the audit log has 1 entry\"))";

    private readonly CodeProject project = new();
    private readonly StepGenerator generator = new(new StepMatcher());

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestCleanup]
    public void Cleanup() => project.Dispose();

    /// <summary>Acceptance scenario @IDE-004.</summary>
    [TestMethod]
    public async Task GeneratedStepRemovesTheDiagnosticAndFailsWhenItRuns()
    {
        string feature = project.Write("Audit.feature", Audit);
        project.Write("AuditSteps.cs", Usings + "public class World { }\npublic static class AuditSteps\n{\n    public static Bindings<World> Create() => new Bindings<World>()\n        .Define(\"the application is open\", (w, s) => { });\n}\n");
        project.Write("AuditFeatureTests.cs", Usings + "public class AuditFeatureTests { public object Bind(ScenarioCase item) => AuditSteps.Create().Bind(item); }");
        project.Write("Other.cs", Usings + "public static class Other { public static Bindings<string> Create() => new Bindings<string>().Define(\"other\", (w, s) => { }); }");
        CollectionAssert.AreEqual(new[] { "TSG003" }, await CodesAsync(feature));

        StepGeneration result = (await CreateAsync(feature, 5))!;
        project.Apply(result.Change);

        Assert.AreEqual(project.PathOf("AuditSteps.cs"), result.Change.Path);
        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(0, (await CodesAsync(feature)).Length);
        NotImplementedException failure = await Assert.ThrowsExactlyAsync<NotImplementedException>(
            () => CodeProject.RunAsync(project.Compile(), "App.AuditSteps", "App.World", feature, "IDE-004"));
        Assert.AreEqual("the audit log has 1 entry", failure.Message);
        Assert.IsNull(await CreateAsync(feature, null));
    }

    public static IEnumerable<object[]> Chains() =>
    [
        // One line.
        [
            "static class S { static Bindings<int> Make() => new Bindings<int>().Define(\"a\", (w, s) => { }); }",
            "static class S { static Bindings<int> Make() => new Bindings<int>().Define(\"a\", (w, s) => { })\n    #; }",
        ],

        // No definition yet.
        [
            "static class S\n{\n    static Bindings<int> Make() => new Bindings<int>();\n}\n",
            "static class S\n{\n    static Bindings<int> Make() => new Bindings<int>()\n        #;\n}\n",
        ],

        // Several lines with comments and Windows line endings.
        [
            "static class S\r\n{\r\n    static Bindings<int> Make() => new Bindings<int>()\r\n        // First.\r\n        .Define(\"a\", (w, s) => { }) // About a.\r\n\r\n        /* Last. */\r\n        .Define(\"b\", (w, s) =>\r\n        {\r\n        }) // About b.\r\n        // .Define(\"old\", (w, s) => { })\r\n        ;\r\n}\r\n",
            "static class S\r\n{\r\n    static Bindings<int> Make() => new Bindings<int>()\r\n        // First.\r\n        .Define(\"a\", (w, s) => { }) // About a.\r\n\r\n        /* Last. */\r\n        .Define(\"b\", (w, s) =>\r\n        {\r\n        }) // About b.\r\n        #\r\n        // .Define(\"old\", (w, s) => { })\r\n        ;\r\n}\r\n",
        ],

        // A comment before the semicolon.
        [
            "static class S\n{\n\tstatic Bindings<int> Make() =>\n\t\tnew Bindings<int>().Define(\"a\", (w, s) => { }) /* end */;\n}\n",
            "static class S\n{\n\tstatic Bindings<int> Make() =>\n\t\tnew Bindings<int>().Define(\"a\", (w, s) => { }) /* end */\n\t\t\t#;\n}\n",
        ],

        // A field, with two spaces.
        [
            "class S\n{\n  /*\n   * Note.\n   */\n  readonly Bindings<int> steps = new Bindings<int>()\n    .DefineAsync(\"a\", (w, s, t) => Task.CompletedTask);\n  object Use() => steps;\n}\n",
            "class S\n{\n  /*\n   * Note.\n   */\n  readonly Bindings<int> steps = new Bindings<int>()\n    .DefineAsync(\"a\", (w, s, t) => Task.CompletedTask)\n    #;\n  object Use() => steps;\n}\n",
        ],

        // A type that the compiler infers.
        [
            "class S\n{\n    readonly Bindings<(int A, string? B)> steps = new();\n    object Use() => steps;\n}\n",
            "class S\n{\n    readonly Bindings<(int A, string? B)> steps = new Bindings<(int A, string? B)>()\n        #;\n    object Use() => steps;\n}\n",
        ],

        // An extension method of the project, and a call that ends the chain.
        [
            "static class S\n{\n    static Bindings<int> AddCommon(this Bindings<int> steps) => steps.Define(\"c\", (w, s) => { });\n    static object Make(ScenarioCase item) => new Bindings<int>()\n        .AddCommon()\n        .Bind(item);\n}\n",
            "static class S\n{\n    static Bindings<int> AddCommon(this Bindings<int> steps) => steps.Define(\"c\", (w, s) => { });\n    static object Make(ScenarioCase item) => new Bindings<int>()\n        .AddCommon()\n        #\n        .Bind(item);\n}\n",
        ],
    ];

    [TestMethod]
    [DynamicData(nameof(Chains))]
    public async Task ChainKeepsItsStyle(string before, string after)
    {
        const string Start = "#nullable enable\nusing System;\nusing System.Threading.Tasks;\nusing TalosStep.Gherkin;\n";
        string feature = project.Write("Audit.feature", Audit.Replace("Given the application is open\n", string.Empty, StringComparison.Ordinal));
        string newLine = before.Contains('\r', StringComparison.Ordinal) ? "\r\n" : "\n";
        string start = Start.ReplaceLineEndings(newLine);
        project.Write("S.cs", start + before);
        project.Compile();

        string text = project.Apply((await CreateAsync(feature, 4))!.Change);

        Assert.AreEqual(start + after.Replace("#", New, StringComparison.Ordinal), text);
        project.Compile();
        Assert.AreEqual(0, (await CodesAsync(feature)).Length);
    }

    /// <summary>Each feature changes only its own registry, and the code knows the type of its context.</summary>
    [TestMethod]
    public async Task TwoRegistriesInOneFileAreNotMixed()
    {
        const string Code = Usings + """
            public class World { public string Name = ""; }
            public class AuditFeatureTests
            {
                static Bindings<World> Steps() => new Bindings<World>()
                    .Define("first", (w, s) => w.Name = "x");
                object Bind(ScenarioCase item) => Steps().Bind(item);
            }
            public class LoginFeatureTests
            {
                static Bindings<int> Steps() => new Bindings<int>()
                    .Define("second", (w, s) => { });
                object Bind(ScenarioCase item) => Steps().Bind(item);
            }

            """;
        project.Write("Steps.cs", Code);
        string audit = project.Write("Audit.feature", "Feature: A\nScenario: s\nGiven first\nThen new one");
        string login = project.Write("Login.feature", "Feature: L\nScenario: s\nGiven second\nThen new one");

        project.Apply((await CreateAsync(login, 4))!.Change);
        string text = project.Apply((await CreateAsync(audit, 4))!.Change);

        const string Added = "\n        .Define(\"new one\", (context, step) => throw new NotImplementedException(\"new one\"));";
        Assert.AreEqual(
            Code.Replace("\"x\");", "\"x\")" + Added, StringComparison.Ordinal).Replace("(\"second\", (w, s) => { });", "(\"second\", (w, s) => { })" + Added, StringComparison.Ordinal),
            text);
        project.Compile();
    }

    [TestMethod]
    [DataRow("I pay 10 of 2.5 to \"Ana (x)\"", @"I pay (-?\d+) of (-?\d+(?:\.\d+)?) to """"([^""""]*)""""",
        "(Number1: int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), Number2: decimal.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), Text3: match.Groups[3].Value)", "values")]
    [DataRow("the total (a+b) is -5.", @"the total \(a\+b\) is (-?\d+)\.", "int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)", "value")]
    [DataRow("there are 5000000000 rows", @"there are (-?\d+) rows", "long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)", "value")]
    [DataRow("I type \"\\d {2}\"", "I type \"\"([^\"\"]*)\"\"", "match.Groups[1].Value", "value")]
    [DataRow("[x] {y} ^$ a|b? c* #1 \\ 7", @"\[x] \{y} \^\$ a\|b\? c\* #(-?\d+) \\ (-?\d+)",
        "(Number1: int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), Number2: int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture))", "values")]
    public async Task ValuesBecomeAnArgument(string sentence, string pattern, string convert, string name)
    {
        const string Code = Usings + "public static class S\n{\n    public static Bindings<object> Create() => new Bindings<object>();\n}\n";
        string feature = project.Write("Audit.feature", $"Feature: A\n@A-1\nScenario: s\nGiven {sentence}");
        project.Write("S.cs", Code);
        string quoted = sentence.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

        string text = project.Apply((await CreateAsync(feature, 4, DefinitionStyle.Pattern))!.Change);

        Assert.AreEqual(
            Code.Replace(
                ">();",
                $">()\n        .Define(@\"{pattern}\",\n            (match, step) => {convert},\n            (context, {name}, token) => throw new NotImplementedException(\"{quoted}\"));",
                StringComparison.Ordinal),
            text);
        NotImplementedException failure = await Assert.ThrowsExactlyAsync<NotImplementedException>(
            () => CodeProject.RunAsync<object>(project.Compile(), "App.S", feature, "A-1"));
        Assert.AreEqual(sentence, failure.Message);
    }

    [TestMethod]
    [DataRow("a simple step")]
    [DataRow("case COV-004 and v1.2.3 on 2026-12-22 at 10:30 from id 007 in x2")]
    [DataRow("the number 99999999999999999999999999999999999999")]
    public async Task SentenceWithoutValuesHasNoPattern(string sentence)
    {
        string feature = project.Write("Audit.feature", $"Feature: A\nScenario: s\nGiven {sentence}");

        Assert.IsNull(await CreateAsync(feature, 3, DefinitionStyle.Pattern));
        Assert.IsNotNull(await CreateAsync(feature, 3));
    }

    [TestMethod]
    public async Task TableAndDocStringAreUsed()
    {
        const string Code = "using TalosStep.Gherkin;\npublic static class S\n{\n    public static Bindings<object> Create() => new Bindings<object>();\n}\n";
        string feature = project.Write(
            "Audit.feature", "Feature: A\n@A-1\nScenario: s\nGiven the users\n| name |\n| Ana |\n@A-2\nScenario: t\nGiven the file\n\"\"\"\ntext\n\"\"\"");
        project.Write("S.cs", Code);

        string text = project.Apply((await CreateAsync(feature, null))!.Change);

        Assert.AreEqual(
            Code.Replace(
                ">();",
                """
                >()
                        .Define("the users", (context, step) =>
                        {
                            // The first row is the header.
                            var table = step.Table;
                            throw new global::System.NotImplementedException("the users");
                        })
                        .Define("the file", (context, step) =>
                        {
                            var document = step.Document?.Text ?? throw new global::System.FormatException("The step needs a Doc String.");
                            throw new global::System.NotImplementedException("the file");
                        });
                """,
                StringComparison.Ordinal),
            text);
        Assembly assembly = project.Compile();
        await Assert.ThrowsExactlyAsync<NotImplementedException>(() => CodeProject.RunAsync<object>(assembly, "S", feature, "A-1"));
        await Assert.ThrowsExactlyAsync<NotImplementedException>(() => CodeProject.RunAsync<object>(assembly, "S", feature, "A-2"));
        File.WriteAllText(feature, "Feature: A\n@A-2\nScenario: t\nGiven the file");
        await Assert.ThrowsExactlyAsync<FormatException>(() => CodeProject.RunAsync<object>(assembly, "S", feature, "A-2"));
    }

    [TestMethod]
    public async Task PatternAlsoReceivesTheTableAndTheDocString()
    {
        const string Code = Usings + "public static class S\n{\n    public static Bindings<object> Create() => new Bindings<object>();\n}\n";
        string feature = project.Write(
            "Audit.feature", "Feature: A\n@A-1\nScenario: s\nGiven 2 users\n| name |\n| Ana |\n@A-2\nScenario: t\nGiven the file \"x\"\n\"\"\"\ntext\n\"\"\"");
        project.Write("S.cs", Code);

        string text = project.Apply((await CreateAsync(feature, null, DefinitionStyle.Pattern))!.Change);

        Assert.AreEqual(
            Code.Replace(
                ">();",
                """"
                >()
                        .Define(@"(-?\d+) users",
                            (match, step) => (Number1: int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), Table: step.Table),
                            (context, values, token) =>
                            {
                                // The first row is the header.
                                var table = values.Table;
                                throw new NotImplementedException("2 users");
                            })
                        .Define(@"the file ""([^""]*)""",
                            (match, step) => (Text1: match.Groups[1].Value, Document: step.Document?.Text ?? throw new FormatException("The step needs a Doc String.")),
                            (context, values, token) => throw new NotImplementedException("the file \"x\""));
                """",
                StringComparison.Ordinal),
            text);
        Assembly assembly = project.Compile();
        await Assert.ThrowsExactlyAsync<NotImplementedException>(() => CodeProject.RunAsync<object>(assembly, "App.S", feature, "A-1"));
        await Assert.ThrowsExactlyAsync<NotImplementedException>(() => CodeProject.RunAsync<object>(assembly, "App.S", feature, "A-2"));
    }

    [TestMethod]
    public async Task AllMissingStepsAreWrittenOnce()
    {
        string feature = project.Write(
            "Audit.feature", "Feature: A\nBackground:\nGiven ready\nScenario Outline: s\nWhen I add <n>\nThen ready\nAnd done\nExamples:\n| n |\n| 1 |\n| 2 |\n| 1 |");
        project.Write("S.cs", Usings + "static class S { static Bindings<int> Make() => new Bindings<int>().Define(\"done\", (w, s) => { }); }");

        StepGeneration sentences = (await CreateAsync(feature, null))!;
        StepGeneration rows = (await CreateAsync(feature, 5, DefinitionStyle.Pattern))!;
        string text = project.Apply(sentences.Change);

        Assert.AreEqual((3, 1), (sentences.Count, rows.Count));
        Assert.AreEqual(1, text.Split(".Define(\"ready\"").Length - 1);
        Assert.AreEqual(0, (await CodesAsync(feature)).Length);
        project.Compile();
    }

    /// <summary>A pattern that also accepts a defined step would make it ambiguous.</summary>
    [TestMethod]
    [DataRow("| 1.5 |\n| 2 |", null)]
    [DataRow("| 3 |", "I add 9")]
    public async Task PatternNeverMakesAStepAmbiguous(string rows, string? defined)
    {
        string feature = project.Write("Audit.feature", $"Feature: A\nScenario Outline: s\nWhen I add <n>\nExamples:\n| n |\n{rows}");
        project.Write("Other.feature", "Feature: O\nScenario: s\nWhen I add 9");
        project.Write("S.cs", $"static class S {{ static Bindings<int> Make() => new Bindings<int>().Define(\"{defined}\", (w, s) => {{ }}); }}");

        Assert.IsNull(await CreateAsync(feature, 3, DefinitionStyle.Pattern));
        Assert.IsNotNull(await CreateAsync(feature, 3));
    }

    [TestMethod]
    public async Task FirstDefinitionCreatesAFile()
    {
        string feature = project.Write("Audit log & <x>.feature", Audit);
        project.Write("World.cs", "namespace My.App;\npublic class World { }");
        project.Write("Old.cs", "namespace Zed { class Old { } }");

        StepGeneration result = (await CreateAsync(feature, 5))!;
        string text = project.Apply(result.Change);

        Assert.IsNull(result.Change.Original);
        Assert.AreEqual(string.Empty, result.Change.Stamp);
        Assert.AreEqual(project.PathOf("Audit_log____x_Steps.cs"), result.Change.Path);
        Assert.AreEqual(
            $$"""
            using System;
            using TalosStep.Gherkin;

            namespace My.App;

            /// <summary>What the steps of one case share.</summary>
            public sealed class Audit_log____x_Context
            {
            }

            /// <summary>The step definitions of Audit log &amp; &lt;x>.feature.</summary>
            public static class Audit_log____x_Steps
            {
                public static Bindings<Audit_log____x_Context> Create() => new Bindings<Audit_log____x_Context>()
                    {{New}};
            }

            """,
            text);

        // The next step goes to the same file, also when the project has other registries.
        project.Write("Other.cs", "using TalosStep.Gherkin;\nstatic class Other { static Bindings<int> Make() => new Bindings<int>().Define(\"x\", (w, s) => { }); }");
        StepGeneration second = (await CreateAsync(feature, 4))!;
        project.Apply(second.Change);
        Assert.AreEqual(result.Change.Path, second.Change.Path);
        Assert.AreEqual(0, (await CodesAsync(feature)).Length);
        project.Compile();
    }

    /// <summary>Several registries without a known owner are not touched, and no existing name is used again.</summary>
    [TestMethod]
    public async Task NewFileDoesNotUseATakenName()
    {
        string feature = project.Write("Audit.feature", Audit);
        project.Write("Two.cs", "using TalosStep.Gherkin;\nstatic class Two { static Bindings<int> A() => new Bindings<int>().Define(\"x\", (w, s) => { }); static Bindings<int> B() => new Bindings<int>().Define(\"y\", (w, s) => { }); }");
        File.WriteAllText(project.PathOf("AuditSteps.cs"), "// Empty.");
        project.Write("Taken.cs", "class AuditSteps2 { }\nclass AuditContext3 { }");

        string text = project.Apply((await CreateAsync(feature, 5, DefinitionStyle.Pattern))!.Change);

        Assert.IsTrue(File.Exists(project.PathOf("AuditSteps4.cs")));
        StringAssert.Contains(text, "using System;\nusing System.Globalization;\nusing TalosStep.Gherkin;\n\nnamespace P;\n");
        StringAssert.Contains(text, "public sealed class AuditContext4");
        project.Compile();
    }

    [TestMethod]
    [DataRow("static class S { static void Add(Bindings<int> steps) => steps.Define(\"a\", (w, s) => { }); }", true)]
    [DataRow("static class S { static void Add(Bindings<int> steps) { if (steps is not null) steps.Define(\"a\", (w, s) => { }); } }", false)]
    public async Task RegistryWithoutCreationUsesItsLastDefinition(string code, bool expected)
    {
        project.Write("Usings.cs", "global using System;");
        string feature = project.Write("Audit.feature", Audit);
        project.Write("S.cs", "using TalosStep.Gherkin;\n" + code);

        StepGeneration? result = await CreateAsync(feature, 5);

        Assert.AreEqual(expected, result is not null);
        if (result is not null)
        {
            StringAssert.Contains(project.Apply(result.Change), "(w, s) => { })\n    .Define(\"the audit log has 1 entry\"");
            project.Compile();
        }
    }

    /// <summary>Without MSBuild, only the text of the project tells whether a short name is safe.</summary>
    [TestMethod]
    [DataRow("<ImplicitUsings>enable</ImplicitUsings>", null, true)]
    [DataRow("<ImplicitUsings> True </ImplicitUsings>", null, true)]
    [DataRow("<ImplicitUsings>disable</ImplicitUsings>", "enable", false)]
    [DataRow("", "enable", true)]
    [DataRow("", null, false)]
    public async Task ShortNamesNeedACertainUsing(string property, string? shared, bool isShort)
    {
        if (shared is not null)
        {
            project.Write("../Directory.Build.props", $"<Project><PropertyGroup><ImplicitUsings>{shared}</ImplicitUsings></PropertyGroup></Project>");
        }

        project.Write("P.csproj", $"<Project><PropertyGroup>{property}</PropertyGroup><ItemGroup><PackageReference Include=\"TalosStep\" /></ItemGroup></Project>");
        string feature = project.Write("Audit.feature", Audit);
        project.Write("S.cs", "using TalosStep.Gherkin;\nstatic class S { static Bindings<int> Make() => new Bindings<int>(); }");

        string text = CodeProject.Edit((await CreateAsync(feature, 5))!.Change);

        StringAssert.Contains(text, isShort ? "throw new NotImplementedException(" : "throw new global::System.NotImplementedException(");
    }

    [TestMethod]
    public void StampChangesWithTheText()
    {
        Assert.AreEqual(FileChange.StampOf("a"), new FileChange("p", "a", []).Stamp);
        Assert.AreNotEqual(FileChange.StampOf("a"), FileChange.StampOf("b"));
    }

    [TestMethod]
    [DataRow("@XML-001\nScenario: a\nGiven x\n@XML-001\nScenario: b\nGiven x\n@xml-002\nScenario: c\nGiven x", "@XML-003")]
    [DataRow("@A-9\nScenario: a\nGiven x\n@A-9\nScenario: b\nGiven x", "@A-10")]
    [DataRow("Scenario Outline: a\nGiven <n>\nExamples:\n| caseId | n |\n| T-08 | 1 |\n| T-08 | 2 |", "T-10")]
    [DataRow("Scenario Outline: a\nGiven <n>\nExamples:\n| caseId | n |\n| T-01 | 1 |\n|  | 2 |", "T-02")]
    [DataRow("Scenario Outline: a\nGiven <n>\nExamples:\n| caseId | n |\n|  | 2 |", null)]
    [DataRow("Scenario Outline: a\nGiven <n>\nExamples:\n| caseId | n |\n| first | 1 |\n| first | 2 |", null)]
    [DataRow("@A-1\nScenario Outline: a T-1\nGiven <n>\nExamples:\n| n |\n| 1 |\n| 2 |", null)]
    public async Task RepeatedIdGetsTheNextFreeOne(string scenarios, string? expected)
    {
        string path = project.Write("A.feature", "Feature: F\n" + scenarios);
        project.Write("B.feature", "Feature: G\n@T-09\nScenario: a\nbroken");
        ProjectSnapshot snapshot = await project.ReadAsync(Token);
        FeatureDocument document = snapshot.Find(path)!;
        EditorProblem problem = new ProblemFinder(new StepMatcher(), new CaseCatalog()).Find(snapshot, document, Token).First(item => item.Code == "TSG005");

        (string Id, FileChange Change)? result = CaseIdSuggester.Create(snapshot, document, problem);

        Assert.AreEqual(expected?.TrimStart('@'), result?.Id);
        if (result is { } found)
        {
            Assert.AreEqual(expected, found.Change.Changes.Single().NewText);
            project.Apply(found.Change);
            Assert.IsFalse((await CodesAsync(path)).Contains("TSG005"));
        }
    }

    private async Task<StepGeneration?> CreateAsync(string feature, int? line, DefinitionStyle style = DefinitionStyle.Sentence)
    {
        ProjectSnapshot snapshot = await project.ReadAsync(Token);
        return generator.Create(snapshot, snapshot.Find(feature)!, line, style, Token);
    }

    private async Task<string[]> CodesAsync(string feature)
    {
        ProjectSnapshot snapshot = await project.ReadAsync(Token);
        return [.. new ProblemFinder(new StepMatcher(), new CaseCatalog()).Find(snapshot, snapshot.Find(feature)!, Token).Select(item => item.Code)];
    }
}
