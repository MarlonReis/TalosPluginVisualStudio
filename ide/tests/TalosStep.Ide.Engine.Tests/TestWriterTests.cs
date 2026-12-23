using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Editing;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Recorder;
using TalosStep.Ide.Engine.Settings;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Writes recordings, inserts them and compiles the result against the real packages.</summary>
[TestClass]
public sealed class TestWriterTests
{
    private const string Usings = "using System;\nusing System.Threading.Tasks;\nusing Microsoft.VisualStudio.TestTools.UnitTesting;\nusing TalosStep;\nusing TalosStep.Core;\nusing TalosStep.Gherkin;\nnamespace App;\n";
    private const string Feature = "Feature: Registration\n\n  @REG-001\n  Scenario: first\n    Given the application is open\n";

    private static readonly ScreenScope _address = new("Address", false);
    private static readonly ScreenScope _dialog = new("Confirmation", true);

    private readonly CodeProject project = new();
    private readonly TestInserter inserter = new(new FeatureAnalyzer());

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestCleanup]
    public void Cleanup() => project.Dispose();

    [TestMethod]
    public async Task AFluentTestCompilesWithTheSuiteOfTheClass()
    {
        string path = project.Write("Tests.cs", Usings + "[TestClass]\npublic sealed class Tests\n{\n    private static readonly Lazy<Suite> _suite = new(() => Talos.Configure().Build());\n\n    public TestContext TestContext { get; set; } = null!;\n\n    [TestMethod]\n    public void Save_the_address() { }\n}\n");
        RecordedStep[] steps =
        [
            Step(TestCommand.Fill, "#Name") with { NeedsValue = true, Control = "Full name" },
            Step(TestCommand.Fill, "#Name") with { Argument = "Ana \"A\"", Control = "Full name" },
            Step(TestCommand.Fill, "#Password") with { NeedsValue = true, IsSecret = true, Control = "Password" },
            Step(TestCommand.Select, "#Country") with { Argument = "Brazil" },
            Step(TestCommand.SetChecked, "#Terms") with { Argument = "true" },
            Step(TestCommand.SetChecked, "#News") with { Argument = "false" },
            Step(TestCommand.Scroll, "#Page") with { Argument = "80" },
            Step(TestCommand.Click, "Save", _address),
            Step(TestCommand.Click, "Yes", _dialog, new ScreenScope("Buttons", false)),
            Step(TestCommand.ShouldDisplay, "Address saved"),
        ];

        WriteTestResult written = await WriteAsync(path, TestStyle.Fluent, steps);
        InsertedCode inserted = await InsertAsync(path, 16, TestStyle.Fluent, written.Code);
        string text = project.Apply(inserted.Files.Single());
        project.Compile();

        StringAssert.Contains(text, """

                [TestMethod]
                public async Task Save_the_address2()
                {
                    const string fullNameText = "TODO"; // TODO: Write the test value.
                    const string fullNameText2 = "Ana \"A\"";
                    string passwordSecret = Environment.GetEnvironmentVariable("TALOSSTEP_PASSWORD") ?? throw new InvalidOperationException("Set the environment variable TALOSSTEP_PASSWORD.");

                    await _suite.Value.Direct("REG-002")
                        .Fill("#Name", fullNameText)
                        .Fill("#Name", fullNameText2)
                        .Fill("#Password", passwordSecret)
                        .Select("#Country", "Brazil")
                        .SetChecked("#Terms")
                        .SetChecked("#News", false)
                        .Scroll("#Page", 80)
                        .Within("Address", panel => panel.Click("Save"))
                        .InDialog("Confirmation", dialog => dialog.Within("Buttons", panel => panel.Click("Yes")))
                        .ShouldDisplay("Address saved")
                        .RunAsync(TestContext.CancellationToken);
                }
            }
            """.ReplaceLineEndings("\n"));
        Assert.DoesNotContain("Thread.Sleep", text);
    }

    [TestMethod]
    public async Task AFluentTestNeedsNoUsingsAndNoSuite()
    {
        string path = project.Write("Tests.cs", "class Tests\n{\n}\n");

        WriteTestResult written = await WriteAsync(path, TestStyle.Fluent, [Step(TestCommand.Click, "Save")], id: "", title: " \n ");
        project.Apply((await InsertAsync(path, 1, TestStyle.Fluent, written.Code)).Files.Single());
        project.Compile();

        StringAssert.Contains(written.Code, "RecordedTest()\n{\n    await global::TalosStep.Talos.Configure().MainWindow(\"Registration\").Build().Direct()\n");
        StringAssert.Contains(written.Code, ".RunAsync();");
        StringAssert.StartsWith(written.Code, "[global::Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod]\n");
    }

    /// <summary>Only a test of the class shows that the short name of the attribute works.</summary>
    [TestMethod]
    public async Task AnotherAttributeDoesNotShowTheNameOfATest()
    {
        string path = project.Write("Tests.cs", "[System.Serializable]\nclass Tests\n{\n}\n");

        WriteTestResult written = await WriteAsync(path, TestStyle.Fluent, [Step(TestCommand.Click, "Save")]);

        StringAssert.StartsWith(written.Code, "[global::Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod]\n");
    }

    [TestMethod]
    [DataRow("public Suite Main => null!;", "Main.Direct")]
    [DataRow("public int Count; public Suite Main = null!;", "Main.Direct")]
    public async Task ASuiteCanBeAPropertyOrAField(string member, string expected)
    {
        string path = project.Write("Tests.cs", Usings + "class Tests { " + member + " }\n");

        StringAssert.Contains((await WriteAsync(path, TestStyle.Fluent, [Step(TestCommand.Click, "Save")])).Code, expected);
    }

    /// <summary>Acceptance of the recorder: the sentences of the project template need no new definition.</summary>
    [TestMethod]
    public async Task AScenarioReusesDefinitionsAndCompiles()
    {
        string feature = project.Write("Registration.feature", Feature);
        string steps = WriteSteps("BusinessPlan", ".Define(\"I click \\\"(.+)\\\"\", (match, step) => match.Groups[1].Value, (plan, name, token) => Task.CompletedTask)");
        RecordedStep fill = Step(TestCommand.Fill, "Name") with { NeedsValue = true, Control = "Name" };
        RecordedStep[] recorded =
        [
            fill,
            fill,
            Step(TestCommand.Click, "Save", _address),
            Step(TestCommand.Click, "Yes"),
            Step(TestCommand.Click, "Yes"),
            Step(TestCommand.ShouldDisplay, "Address saved"),
            Step(TestCommand.ShouldHaveValue, "Name") with { Argument = "Ana", Control = "Name" },
            Step(TestCommand.Fill, "Password") with { NeedsValue = true, IsSecret = true },
        ];

        WriteTestResult written = await WriteAsync(feature, TestStyle.Gherkin, recorded);
        InsertedCode inserted = await InsertAsync(feature, 1, TestStyle.Gherkin, written.Code, written.Definitions);
        string scenario = project.Apply(inserted.Files[0]);
        string code = project.Apply(inserted.Files[1]);
        project.Compile();

        CollectionAssert.AreEqual(new[] { "I click \"Yes\"" }, written.Reused.ToArray());
        Assert.AreEqual(Feature + """

              @REG-002
              Scenario: Save the address
                When I fill "Name" with the test value
                And I fill "Name" with the test value (2)
                And in "Address", I click "Save"
                And I click "Yes"
                And I click "Yes"
                Then I see "Address saved"
                And "Name" has "Ana"
                When I fill "Password" with the secret value

            """.ReplaceLineEndings("\n"), scenario);
        Assert.AreEqual(steps, inserted.Files[1].Path);
        StringAssert.Contains(code, "        .Define(\"in \\\"Address\\\", I click \\\"Save\\\"\", (context, step) => context.Act(new StepOrigin(step.Phase, step.Text, step.Origin.File, step.Origin.Line), ui => ui.Within(\"Address\", panel => panel.Click(\"Save\"))))\n");
        StringAssert.Contains(code, "            const string nameText = \"TODO\"; // TODO: Write the test value.\n");
        StringAssert.Contains(code, "context.Check(new StepOrigin(");
        Assert.AreEqual(0, (await UndefinedAsync(feature)).Length);
    }

    [TestMethod]
    [DataRow("IDirect", "context.Click(\"Save\")")]
    [DataRow("World", "context.Plan.Act(")]
    [DataRow("Other", "context.Screen.Click(\"Save\")")]
    [DataRow("string", "throw new NotImplementedException(")]
    public async Task ADefinitionUsesWhatTheContextOffers(string context, string expected)
    {
        string feature = project.Write("Registration.feature", Feature);
        project.Write("World.cs", Usings + "public class World { public void Go() { } private readonly BusinessPlan? hidden = null; public static BusinessPlan? Shared; public BusinessPlan Plan => hidden!; }\npublic class Other { public int Count = 1; public IDirect Screen = null!; }");
        WriteSteps(context, ".Define(\"other\", (w, s) => { })");

        WriteTestResult written = await WriteAsync(feature, TestStyle.Gherkin, [Step(TestCommand.Click, "Save")], id: "x", title: " ");
        InsertedCode inserted = await InsertAsync(feature, 1, TestStyle.Gherkin, written.Code, written.Definitions);
        project.Apply(inserted.Files[1]);

        StringAssert.Contains(written.Definitions, expected);
        Assert.StartsWith("Scenario: Recorded test\n", written.Code);
        project.Compile();
    }

    [TestMethod]
    public void EveryCommandHasASentence()
    {
        (RecordedStep Step, string Text)[] cases =
        [
            (Step(TestCommand.Select, "C") with { Argument = "B" }, "I select \"B\" in \"C\""),
            (Step(TestCommand.Select, "C"), "I select \"TODO\" in \"C\""),
            (Step(TestCommand.SetChecked, "C") with { Argument = "true" }, "I check \"C\""),
            (Step(TestCommand.SetChecked, "C") with { Argument = "false" }, "I clear \"C\""),
            (Step(TestCommand.Scroll, "C") with { Argument = "5" }, "I scroll \"C\" to 5 percent"),
            (Step(TestCommand.ShouldNotDisplay, "C"), "I do not see \"C\""),
            (Step(TestCommand.ShouldHaveValue, "C"), "\"C\" has the expected value"),
            (Step(TestCommand.ShouldBeEnabled, "C\n D"), "\"C D\" is enabled"),
            (Step(TestCommand.Click, "C", _dialog), "in the dialog \"Confirmation\", I click \"C\""),
        ];

        foreach ((RecordedStep step, string text) in cases)
        {
            Assert.AreEqual(text, StepSentence.Of(step));
        }
    }

    [TestMethod]
    public void NamesAreValidAndNew()
    {
        HashSet<string> used = [];

        Assert.AreEqual("_1stNameText", CommandCode.NameOf(Step(TestCommand.Fill, "x") with { Control = "1st name" }, used));
        Assert.AreEqual("text", CommandCode.NameOf(Step(TestCommand.Fill, "x"), used));
        Assert.AreEqual("text2", CommandCode.NameOf(Step(TestCommand.Fill, "x"), used));
        StringAssert.Contains(CommandCode.Declare(Step(TestCommand.Fill, "x") with { IsSecret = true, Control = "é" }, "a", (_, name) => name), "TALOSSTEP_SECRET");
        Assert.AreEqual(".Scroll(\"x\", 100)", CommandCode.Write(Step(TestCommand.Scroll, "x"), "", _ => true));
        Assert.AreEqual(".Scroll(\"x\", 0)", CommandCode.Write(Step(TestCommand.Scroll, "x") with { Argument = "-5" }, "", _ => true));
        Assert.AreEqual(".Scroll(\"x\", 100)", CommandCode.Write(Step(TestCommand.Scroll, "x") with { Argument = "250" }, "", _ => true));
        Assert.AreEqual(".Select(\"x\", \"TODO\")", CommandCode.Write(Step(TestCommand.Select, "x"), "", _ => true));
    }

    [TestMethod]
    public async Task RecordingsThatCannotBecomeATestAreRefused()
    {
        string feature = project.Write("Registration.feature", Feature);
        string code = project.Write("Empty.cs", "namespace App;\n");
        RecordedStep click = Step(TestCommand.Click, "Save");

        Assert.AreEqual(EditRefusal.NoProject, TestWriter.Write(null, Request(feature, TestStyle.Gherkin, [click])).Refusal);
        Assert.AreEqual(EditRefusal.NothingRecorded, (await WriteAsync(feature, TestStyle.Gherkin, [])).Refusal);
        Assert.AreEqual(EditRefusal.ScopedCheck, (await WriteAsync(feature, TestStyle.Gherkin, [Step(TestCommand.ShouldDisplay, "x", _address)])).Refusal);
        Assert.AreEqual(EditRefusal.NotInClass, (await WriteAsync(code, TestStyle.Fluent, [click])).Refusal);
        Assert.AreEqual(EditRefusal.NotInClass, (await WriteAsync(feature, TestStyle.Fluent, [click])).Refusal);
        Assert.AreEqual(EditRefusal.InvalidFeature, (await WriteAsync(code, TestStyle.Gherkin, [click])).Refusal);
        Assert.AreEqual(EditRefusal.NoRegistry, (await WriteAsync(feature, TestStyle.Gherkin, [click])).Refusal);
        project.Write("Steps.cs", Usings + "static class S { public static void Add(Bindings<string> steps) { } }");
        Assert.AreEqual(EditRefusal.NoRegistry, (await WriteAsync(feature, TestStyle.Gherkin, [click])).Refusal);
    }

    [TestMethod]
    [DataRow("public void A() { } } class Evil {")]
    [DataRow("public void A() { ")]
    [DataRow("public int a;")]
    [DataRow("public void A() { }\npublic void B() { }")]
    [DataRow("")]
    public async Task CodeThatIsNotOneMethodIsRefused(string code)
    {
        string path = project.Write("Tests.cs", "class Tests { }");

        Assert.AreEqual(EditRefusal.InvalidCode, (await InsertAsync(path, 1, TestStyle.Fluent, code)).Refusal);
    }

    [TestMethod]
    [DataRow("class A { }\nclass B\n{\n    class C\n    {\n        int x; // About x.\n    }\n}\n", 6, "class A { }\nclass B\n{\n    class C\n    {\n        int x; // About x.\n\n        void M() { }\n    }\n}\n")]
    [DataRow("class A { }", 1, "class A {\n    void M() { }\n }")]
    [DataRow("class A { int x; }\n\n", 3, "class A { int x;\n\n    void M() { }\n }\n\n")]
    [DataRow("class A\n{\n    int x;\n\n    int y;\n}\n", 4, "class A\n{\n    int x;\n\n    void M() { }\n\n    int y;\n}\n")]
    public async Task AMethodGoesAfterTheMemberAtTheCursor(string before, int line, string after)
    {
        string path = project.Write("Tests.cs", before);

        InsertedCode inserted = await InsertAsync(path, line, TestStyle.Fluent, "void M() { }");

        Assert.AreEqual(after, CodeProject.Edit(inserted.Files.Single()));
    }

    [TestMethod]
    public async Task AMethodNeedsAClassOfTheProject()
    {
        string path = project.Write("Tests.cs", "class A { }\n\nclass B { }\n");

        Assert.AreEqual(EditRefusal.NotInClass, (await InsertAsync(path, 2, TestStyle.Fluent, "void M() { }")).Refusal);
        StringAssert.Contains(
            CodeProject.Edit((await InsertAsync(path, 1, TestStyle.Fluent, "void M() { }")).Files.Single()), "M() { }\n }\n\nclass B { }");
        path = project.Write("Tests.cs", "class A\n{\n}\nclass B\n{\n}\n");
        StringAssert.Contains(
            CodeProject.Edit((await InsertAsync(path, 3, TestStyle.Fluent, "void M() { }")).Files.Single()), "M() { }\n}\nclass B");
        path = project.Write("Tests.cs", "class A { }");
        Assert.AreEqual(EditRefusal.None, (await InsertAsync(path, 99, TestStyle.Fluent, "void M() { }")).Refusal);
        Assert.AreEqual(EditRefusal.NoProject, (await InsertAsync("/other.cs", 2, TestStyle.Fluent, "void M() { }")).Refusal);
        Assert.AreEqual(EditRefusal.NoProject, inserter.Insert(null, new InsertTestRequest(path, 1, TestStyle.Fluent, "", ""), Token).Refusal);
    }

    [TestMethod]
    public async Task AScenarioMustLeaveTheFeatureValid()
    {
        string feature = project.Write("Registration.feature", Feature);
        string broken = project.Write("Broken.feature", "Feature\n");
        string empty = project.Write("Empty.feature", "Feature: Empty");
        const string Good = "Scenario: s\n    Given the application is open\n\n";

        Assert.AreEqual(EditRefusal.InvalidFeature, (await InsertAsync(broken, 1, TestStyle.Gherkin, Good)).Refusal);
        Assert.AreEqual(EditRefusal.InvalidFeature, (await InsertAsync("/other.feature", 1, TestStyle.Gherkin, Good)).Refusal);
        Assert.AreEqual(EditRefusal.InvalidFeature, (await InsertAsync(feature, 1, TestStyle.Gherkin, "Scenario: s")).Refusal);
        Assert.AreEqual(EditRefusal.InvalidFeature, (await InsertAsync(feature, 1, TestStyle.Gherkin, "Given another step")).Refusal);
        Assert.AreEqual(EditRefusal.InvalidFeature, (await InsertAsync(feature, 1, TestStyle.Gherkin, "@REG-001\n" + Good)).Refusal);
        Assert.AreEqual(EditRefusal.NoRegistry, (await InsertAsync(feature, 1, TestStyle.Gherkin, Good, ".Define(\"a\", (c, s) => { })")).Refusal);
        InsertedCode inserted = await InsertAsync(empty, 1, TestStyle.Gherkin, "Scenario: s\n\n    Given a");
        Assert.AreEqual("Feature: Empty\n\n  Scenario: s\n\n      Given a\n", CodeProject.Edit(inserted.Files.Single()));
    }

    [TestMethod]
    [DataRow(".Define(\"a\", (c, s) => { }); Evil(")]
    [DataRow(".Define(\"a\", (c, s) => { }); Evil()")]
    [DataRow(".Length")]
    [DataRow(".Define(")]
    public async Task DefinitionsThatAreNotCallsAreRefused(string definitions)
    {
        string feature = project.Write("Registration.feature", Feature);
        WriteSteps("BusinessPlan", ".Define(\"other\", (w, s) => { })");

        Assert.AreEqual(
            EditRefusal.InvalidCode, (await InsertAsync(feature, 1, TestStyle.Gherkin, "Scenario: s\n    Given a", definitions)).Refusal);
    }

    public static IEnumerable<object[]> Cursors() =>
    [
        ["Talos.Window(\"x\").Click(\"a\")█.RunAsync();", "Talos.Window(\"x\").Click(\"a\").Click(\"Save\").RunAsync();"],
        ["Talos.Window(\"x\").Click(\"a█\").RunAsync();", "Talos.Window(\"x\").Click(\"a\").Click(\"Save\").RunAsync();"],
        ["Talos.Window(\"x\").Click(\"a\").RunAsync(█);", "Talos.Window(\"x\").Click(\"a\").Click(\"Save\").RunAsync();"],
        ["Talos.Win█dow(\"x\").RunAsync();", "Talos.Window(\"x\").Click(\"Save\").RunAsync();"],
        [
            "Talos.Window(\"x\")\n    .Click(\"a\") // First.\n    █\n    .RunAsync();",
            "Talos.Window(\"x\")\n    .Click(\"a\") // First.\n    .Click(\"Save\")\n    \n    .RunAsync();",
        ],
        ["Talos.Window(\"x\") // First.\n    █.RunAsync();", "Talos.Window(\"x\") // First.\n            .Click(\"Save\")\n    .RunAsync();"],
        ["Talos.Window(\"x\").Within(\"p\", ui => ui.Click(\"a\")█);", "Talos.Window(\"x\").Within(\"p\", ui => ui.Click(\"a\").Click(\"Save\"));"],
        ["Talos.Window(\"x\").Within(\"p\", ui => ui█.Click(\"a\"));", "Talos.Window(\"x\").Within(\"p\", ui => ui.Click(\"Save\").Click(\"a\"));"],
        ["Talos.Window(\"x\").Within(\"p\", ui => { █ });", "Talos.Window(\"x\").Within(\"p\", ui => { ui.Click(\"Save\");  });"],
        ["Talos.Window(\"x\").Within(\"p\", ui => {█});", "Talos.Window(\"x\").Within(\"p\", ui => { ui.Click(\"Save\"); });"],
        ["Talos.Window(\"x\").Within(\"p\", ui => { ui.Click(\"a\"); █ });", "Talos.Window(\"x\").Within(\"p\", ui => { ui.Click(\"a\"); ui.Click(\"Save\");  });"],
        [
            "Talos.Window(\"x\").Within(\"p\", ui => {█}).Within(\"q\", ui => { });",
            "Talos.Window(\"x\").Within(\"p\", ui => { ui.Click(\"Save\"); }).Within(\"q\", ui => { });",
        ],
        ["Talos.Window(\"x\").Within(\"p\", ui => { █ui.Click(\"a\"); });", "Talos.Window(\"x\").Within(\"p\", ui => { ui.Click(\"Save\"); ui.Click(\"a\"); });"],
        [
            "Talos.Window(\"x\").Within(\"p\", ui =>\n        {\n            ui.Click(\"a\"); // First.\n            █\n        });",
            "Talos.Window(\"x\").Within(\"p\", ui =>\n        {\n            ui.Click(\"a\"); // First.\n            ui.Click(\"Save\");\n            \n        });",
        ],
    ];

    [TestMethod]
    [DynamicData(nameof(Cursors))]
    public async Task ACommandGoesToTheCursor(string before, string after)
    {
        InsertedCode inserted = await CommandAsync(before, Step(TestCommand.Click, "Save"));

        Assert.AreEqual(EditRefusal.None, inserted.Refusal);
        Assert.AreEqual(Method(after), CodeProject.Edit(inserted.Files.Single()));
        project.Apply(inserted.Files.Single());
        project.Compile();
    }

    [TestMethod]
    public async Task ACommandKeepsItsScopeAndNewNames()
    {
        InsertedCode inserted = await CommandAsync("int panel = 1; _ = panel; Talos.Window(\"x\").Click(\"a\")█;", Step(TestCommand.Click, "Save", _address));

        StringAssert.Contains(CodeProject.Edit(inserted.Files.Single()), ".Click(\"a\").Within(\"Address\", panel2 => panel2.Click(\"Save\"));");
    }

    [TestMethod]
    [DataRow("int a = 1;█", TestCommand.Click, EditRefusal.NotInChain)]
    [DataRow("System.Missing(█);", TestCommand.Click, EditRefusal.NotInChain)]
    [DataRow("Action<int> a = b => { █ };", TestCommand.Click, EditRefusal.NotInChain)]
    [DataRow("Talos.Configure().Bu█ild();", TestCommand.Click, EditRefusal.NotInChain)]
    [DataRow("Talos.Window(\"x\").Within(\"p\", ui => ui.Click(\"a\")█);", TestCommand.ShouldDisplay, EditRefusal.WrongStep)]
    [DataRow("Talos.Window(\"x\").Within(\"p\", ui => { █ });", TestCommand.ShouldDisplay, EditRefusal.WrongStep)]
    [DataRow("Talos.Configure().Build().BusinessCase(\"a\").Check(null!, ui => ui.ShouldDisplay(\"a\")█);", TestCommand.Click, EditRefusal.WrongStep)]
    public async Task ACommandInTheWrongPlaceIsRefused(string code, TestCommand command, EditRefusal refusal) =>
        Assert.AreEqual(refusal, (await CommandAsync(code, Step(command, "Save"))).Refusal);

    [TestMethod]
    public async Task ACommandNeedsAFileOfTheProjectAndAPossibleScope()
    {
        InsertCommandRequest request = new("/other.cs", 1, 1, Step(TestCommand.Click, "Save"));
        string path = project.Write("Field.cs", "class F { void A() { } int x; }");

        Assert.AreEqual(EditRefusal.NoProject, CommandInserter.Insert(null, request).Refusal);
        Assert.AreEqual(EditRefusal.NoProject, CommandInserter.Insert(await project.ReadAsync(Token), request).Refusal);
        Assert.AreEqual(EditRefusal.NotInChain, CommandInserter.Insert(await project.ReadAsync(Token), request with { Path = path, Line = 9, Column = 99 }).Refusal);
        Assert.AreEqual(EditRefusal.NotInChain, CommandInserter.Insert(await project.ReadAsync(Token), request with { Path = path }).Refusal);
        Assert.AreEqual(EditRefusal.ScopedCheck, (await CommandAsync("Talos.Window(\"x\")█.RunAsync();", Step(TestCommand.ShouldDisplay, "a", _address))).Refusal);
        Assert.AreEqual(EditRefusal.None, (await CommandAsync("Talos.Window(\"x\")█.RunAsync();", Step(TestCommand.ShouldDisplay, "a"))).Refusal);
    }

    [TestMethod]
    public async Task MasksComeFromTheCode()
    {
        project.Write("Suite.cs", Usings + "class S { static string[] Mask(params string[] ids) => ids; static object other = Mask(\"Other\").Clone(); const string Salary = \"#Salary\"; object a = Talos.Configure().Evidence(e => e.Mask(Salary, \"Account\").Mask(new[] { \"A\" }).Mask(new string[] { \"B\" }).Mask([\"C\"])); }");

        MaskList known = MaskReader.Read(await project.ReadAsync(Token), Token);
        project.Write("More.cs", Usings + "class M { object a(string id, string[] ids) => Talos.Configure().Evidence(e => e.Mask(id).Mask([..ids]).Mask(new string[1])); }");
        MaskList unknown = MaskReader.Read(await project.ReadAsync(Token), Token);

        CollectionAssert.AreEqual(new[] { "A", "Account", "B", "C", "Salary" }, known.Ids.ToArray());
        var last = await project.ReadAsync(Token);
        Assert.ThrowsExactly<OperationCanceledException>(() => MaskReader.Read(last, new CancellationToken(canceled: true)));
        Assert.IsTrue(known.IsCertain);
        Assert.IsFalse(unknown.IsCertain);
    }

    /// <summary>The cursor is above the second method, so the test goes between both.</summary>
    [TestMethod]
    [DataRow(9, "A New B")]
    [DataRow(10, "A New B")]
    [DataRow(11, "A B New")]
    public async Task ATestIsInsertedWhereTheCursorIs(int line, string expected)
    {
        string path = project.Write("Two.cs", Usings + "class Two\n{\n    void A() { }\n\n    void B() { }\n}\n");
        int above = Usings.Count(letter => letter == '\n') - 7;

        string text = project.Apply((await InsertAsync(path, line + 1 + above, TestStyle.Fluent, "void New() { }")).Files.Single());

        Assert.AreEqual(expected, string.Join(' ', System.Text.RegularExpressions.Regex.Matches(text, @"void (\w+)").Select(match => match.Groups[1].Value)));
    }

    private static RecordedStep Step(TestCommand command, string selector, params ScreenScope[] scopes) =>
        new() { Command = command, Selector = selector, Scopes = scopes };

    private static string Method(string code) => Usings + "class C\n{\n    void Run()\n    {\n        " + code + "\n    }\n}\n";

    private static WriteTestRequest Request(string path, TestStyle style, RecordedStep[] steps, string id = "REG-002", string title = "Save the address") =>
        new() { Path = path, Style = style, CaseId = id, Title = title, Window = "Registration", Steps = steps };

    private string WriteSteps(string context, string definition) => project.Write(
        "RegistrationSteps.cs",
        Usings + $"public static class RegistrationSteps\n{{\n    public static Bindings<{context}> Create() => new Bindings<{context}>()\n        .Define(\"the application is open\", (w, s) => {{ }})\n        {definition};\n}}\n");

    private async Task<WriteTestResult> WriteAsync(string path, TestStyle style, RecordedStep[] steps, string id = "REG-002", string title = "Save the address") =>
        TestWriter.Write(await project.ReadAsync(Token), Request(path, style, steps, id, title));

    private async Task<InsertedCode> InsertAsync(string path, int line, TestStyle style, string code, string definitions = "") =>
        inserter.Insert(await project.ReadAsync(Token), new InsertTestRequest(path, line, style, code, definitions), Token);

    private async Task<InsertedCode> CommandAsync(string marked, RecordedStep step)
    {
        (string text, TalosStep.Ide.Engine.Editor.TextPosition position) = EditorProject.ReadCursor(Method(marked));
        string path = project.Write("C.cs", text);
        return CommandInserter.Insert(await project.ReadAsync(Token), new InsertCommandRequest(path, position.Line + 1, position.Character + 1, step));
    }

    private async Task<string[]> UndefinedAsync(string feature)
    {
        var snapshot = await project.ReadAsync(Token);
        return
        [
            .. new TalosStep.Ide.Engine.Matching.StepMatcher().Match(snapshot.Find(feature)!, snapshot.Bindings, snapshot.IsPartial, Token).Steps
                .Where(step => step.Status != StepStatus.Matched).Select(step => step.Text),
        ];
    }
}
