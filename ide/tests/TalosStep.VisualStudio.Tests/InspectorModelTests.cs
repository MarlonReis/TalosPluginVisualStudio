using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Screens;

namespace TalosStep.VisualStudio.Tests;

/// <summary>The inspector and the recorder windows, without Visual Studio and without an application.</summary>
[TestClass]
public sealed class InspectorModelTests
{
    private readonly CultureInfo language = CultureInfo.CurrentUICulture;
    private readonly FakeShell shell = new() { Projects = ["/t/T.csproj"] };
    private readonly ScriptedHost code = new();
    private readonly ScriptedHost screen = new();
    private readonly LastCaret caret = new();
    private readonly Dictionary<string, Func<object, object>> answers = [];
    private bool isCertain = true;
    private string? tested;

    public TestContext TestContext { get; set; } = null!;

    private InspectorService Service => new(
        new InspectorHost(screen),
        new HostService(code, new FakeSolutions(new SolutionInfo(Path.Combine(Path.GetTempPath(), "App.sln"), []))),
        shell);

    [TestInitialize]
    public void Prepare()
    {
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        answers[ProtocolInfo.ScreenWindowsMethod] = _ => new ScreenWindowList(
            [new ScreenWindow("w1", "Registration", "PayrollDemo", 5, true), new ScreenWindow("w2", "Admin", "Tool", 6, false)]);
        answers[ProtocolInfo.HighlightMethod] = _ => true;
        answers[ProtocolInfo.ListMasksMethod] = _ => new MaskList(["#Salary"], isCertain);
        answers[ProtocolInfo.ReadSettingsMethod] = _ => new SettingsResult
        {
            Settings =
            [
                new SettingInfo
                {
                    Name = "application", Kind = SettingValueKind.Executable, Variable = "TALOSSTEP_APPLICATION", Value = tested,
                    Origin = SettingOrigin.File, Problem = SettingProblem.None,
                },
            ],
            UnknownKeys = [],
        };
        screen.Answer = code.Answer = (method, request, _) => Task.FromResult(answers[method](request));
    }

    [TestCleanup]
    public void Restore() => CultureInfo.CurrentUICulture = language;

    [TestMethod]
    public async Task AnElevatedWindowIsListedAndExplained()
    {
        isCertain = false;
        InspectorModel model = await OpenAsync(string.Empty);

        CollectionAssert.AreEqual(new[] { "Registration (PayrollDemo)", "Admin (Tool) - no access" }, model.Windows.Select(item => item.Text).ToArray());
        Assert.AreEqual((Strings.ScreenChoose, Strings.ScreenMasksUnknown), (model.Message, model.MaskNote));
        await RunAsync(model.RefreshTree);
        Assert.AreEqual(Strings.ScreenChoose, model.Message);
        model.SelectedWindow = "w2";
        foreach (AsyncCommand command in new[] { model.RefreshTree, model.Pick, model.ShowPicture, model.Test, model.Toggle, model.Select })
        {
            await RunAsync(command, "x");
            Assert.AreEqual(Strings.ScreenElevated, model.Message);
        }

        // A window that closed is not replaced by another one.
        answers[ProtocolInfo.ScreenWindowsMethod] = _ => new ScreenWindowList([new ScreenWindow("w1", "Registration", "PayrollDemo", 5, true)]);
        await RunAsync(model.RefreshWindows);
        Assert.AreEqual((Strings.ScreenChoose, ""), (model.Message, model.SelectedWindow));

        answers[ProtocolInfo.ScreenWindowsMethod] = _ => new ScreenWindowList([]);
        model.SelectedWindow = null!;
        await RunAsync(model.RefreshWindows);
        Assert.AreEqual((Strings.ScreenNoWindows, ""), (model.Message, model.SelectedWindow));
        Assert.IsFalse(screen.Requests.Any(item => item.Method is ProtocolInfo.PickMethod or ProtocolInfo.PictureMethod));
    }

    /// <summary>A folder that is open in Windows can have the name of the application.</summary>
    [TestMethod]
    public async Task TheApplicationOfTheTestsComesFirst()
    {
        tested = @"C:\RM\Bin\RM.exe";
        ScreenWindow folder = new("w1", "RM - File Explorer", "explorer", 5, true);
        ScreenWindow login = new("w2", "TOTVS", "rm", 6, true);
        answers[ProtocolInfo.ScreenWindowsMethod] = _ => new ScreenWindowList([folder, login]);
        InspectorModel model = new(Service, shell, caret);
        await model.OpenAsync(TestContext.CancellationToken);
        CollectionAssert.AreEqual(
            new[] { "TOTVS (rm) - application of the tests", "RM - File Explorer (explorer)" }, model.Windows.Select(item => item.Text).ToArray());
        Assert.AreEqual(("w2", ""), (model.SelectedWindow, model.Message));

        // The choice of the person stays.
        model.SelectedWindow = "w1";
        List<string> sent = [];
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(model.SelectedWindow))
            {
                sent.Add(model.SelectedWindow);
            }
        };
        await RunAsync(model.RefreshWindows);
        Assert.AreEqual(("w1", 0), (model.SelectedWindow, sent.Count));

        // The list on the screen loses its choice when the items change, so the choice is sent again as a new value.
        answers[ProtocolInfo.ScreenWindowsMethod] = _ => new ScreenWindowList([folder with { Title = "Bin" }, login]);
        await RunAsync(model.RefreshWindows);
        CollectionAssert.AreEqual(new[] { "", "w1" }, sent);

        // Nobody can know which one of two windows is meant.
        answers[ProtocolInfo.ScreenWindowsMethod] = _ => new ScreenWindowList([login, login with { Id = "w3", Title = "Notice" }]);
        await RunAsync(model.RefreshWindows);
        Assert.AreEqual((Strings.ScreenChoose, ""), (model.Message, model.SelectedWindow));
    }

    [TestMethod]
    public async Task TheTreeLoadsByLevelAndKeepsTheSelection()
    {
        Dictionary<string, ScreenControl[]> levels = new()
        {
            [""] = [Control("a", "Group", "Address", hasChildren: true), Control("c", "Group", "Contact", hasChildren: true)],
            ["a"] = [Control("a1", "Button", "Save", hasChildren: true)],
            ["a1"] = [Control("a2", "Text", "Save")],
        };
        answers[ProtocolInfo.ScreenChildrenMethod] = request => new ScreenChildrenResult(
            levels.GetValueOrDefault(((ScreenChildrenRequest)request).Parent ?? "", []), false, false);
        answers[ProtocolInfo.InspectMethod] = _ => Inspection(Control("a2", "Text", "Save"), Control("a", "Group", "Address"), Control("a1", "Button", "Save"));
        InspectorModel model = await OpenAsync();

        await RunAsync(model.RefreshTree);
        CollectionAssert.AreEqual(new[] { "\u25B8 Group \"Address\"", "\u25B8 Group \"Contact\"" }, Lines(model));
        await RunAsync(model.Toggle, "a");
        CollectionAssert.AreEqual(new[] { "\u25BE Group \"Address\"", "\u25B8 Button \"Save\"", "\u25B8 Group \"Contact\"" }, Lines(model));
        await RunAsync(model.Toggle, "a");
        Assert.HasCount(2, model.Rows);

        await RunAsync(model.Select, "a2");
        CollectionAssert.AreEqual(
            new[] { "\u25BE Group \"Address\"", "\u25BE Button \"Save\"", " Text \"Save\"", "\u25B8 Group \"Contact\"" }, Lines(model));
        ControlRow row = model.Rows[2];
        Assert.AreEqual((true, "32,0,0,0"), (row.IsSelected, row.Margin));

        await RunAsync(model.RefreshTree);
        Assert.AreSame(row, model.Rows[2]);
        levels["a1"] = [];
        await RunAsync(model.RefreshTree);
        Assert.AreEqual((" Text \"Save\" (no longer exists)", true), (Lines(model)[2], model.Rows[2].IsGone));
        Assert.AreEqual((true, model.Rows[1].Margin), (model.Rows[2].IsSelected, model.Rows[2].Margin));

        levels["a"] = [];
        answers[ProtocolInfo.ScreenChildrenMethod] = request => new ScreenChildrenResult(levels.GetValueOrDefault(((ScreenChildrenRequest)request).Parent ?? "", []), false, true);
        await RunAsync(model.RefreshTree);
        Assert.AreEqual(Strings.InspectorPartial, model.Message);
        answers[ProtocolInfo.ScreenChildrenMethod] = _ => new ScreenChildrenResult([], true, false);
        await RunAsync(model.RefreshTree);
        Assert.AreEqual(Strings.ControlRemoved, model.Message);
        Assert.AreEqual("0,0,0,0", model.Rows.Single().Margin);

        model.SelectedWindow = "w2";
        Assert.IsEmpty(model.Rows);
    }

    /// <summary>The acceptance case of the inspector: two "Save" buttons, one in "Address" and one in "Contact".</summary>
    [TestMethod]
    [TestProperty("Requirement", "IDE-008")]
    public async Task APickedButtonSuggestsItsPanelAndTheTestSendsNoInput()
    {
        SelectorSuggestion scoped = new("Save", [new ScreenScope("Address", false)], [SelectorWarning.DependsOnLanguage]);
        answers[ProtocolInfo.PickMethod] = _ => new PickResult("a1");
        answers[ProtocolInfo.ScreenChildrenMethod] = _ => new ScreenChildrenResult([], false, false);
        answers[ProtocolInfo.InspectMethod] = _ => new InspectionResult(
            new ControlDetail { Control = Control("a1", "Button", "Save"), Patterns = [ControlPattern.Invoke] }, [scoped], ["Click", "ShouldDisplay"]);
        answers[ProtocolInfo.TestSelectorMethod] = request => ((SelectorRequest)request).Scopes.Count == 0
            ? new SelectorResult(SelectorStatus.Ambiguous, [Control("a1", "Button", "Save"), Control("c1", "Button", "Save")])
            : new SelectorResult(SelectorStatus.Found, [Control("a1", "Button", "Save")]) { Warnings = [SelectorWarning.HiddenInEvidence] };
        InspectorModel model = await OpenAsync();

        await RunAsync(model.Pick);
        Assert.AreEqual("Within(\"Address\") \u203A \"Save\"", model.Suggestions.Single().Text);
        Assert.AreEqual(("Save", "Address", "", "Click"), (model.Selector, model.Panels, model.Dialog, model.Command));
        StringAssert.Contains(model.Details, "Type: Button");

        model.Panels = null!;
        await RunAsync(model.Test);
        StringAssert.StartsWith(model.Result, "2 controls match.");
        Assert.HasCount(2, model.Matches);
        await RunAsync(model.Use, "0");
        Assert.AreEqual("One control. A test uses this one. The evidence hides this selector.", model.Result);
        await RunAsync(model.Use, "9");

        CollectionAssert.AreEquivalent(
            new[]
            {
                ProtocolInfo.ScreenWindowsMethod, ProtocolInfo.PickMethod, ProtocolInfo.InspectMethod, ProtocolInfo.HighlightMethod,
                ProtocolInfo.ScreenChildrenMethod, ProtocolInfo.TestSelectorMethod,
            },
            screen.Requests.Select(item => item.Method).Distinct().ToArray());
        CollectionAssert.AreEqual(new[] { "#Salary" }, screen.Requests.Select(item => item.Request).OfType<SelectorRequest>().First().Masks.ToArray());
    }

    [TestMethod]
    public async Task ACommandGoesToTheLastCursorInCode()
    {
        answers[ProtocolInfo.InsertCommandMethod] = _ => new EditResult(EditRefusal.None, [new FileEditInfo { Path = "/t/A.cs", OriginalText = "", Edits = [] }]);
        InspectorModel model = await OpenAsync();
        await RunAsync(model.Insert);
        Assert.AreEqual(Strings.InspectorChooseCommand, model.Message);

        (model.Command, model.Selector, model.Dialog, model.Panels) = ("Click", "Yes", "Confirmation", "Outer > Inner");
        await RunAsync(model.Insert);
        Assert.AreEqual(Strings.InspectorNoCursor, model.Message);
        caret.Set(new SourcePosition("/t/A.feature", 1, 1));
        await RunAsync(model.Insert);
        Assert.AreEqual(Strings.InspectorNoCursor, model.Message);
        caret.Set(new SourcePosition("/t/A.cs", 7, 3));
        await RunAsync(model.Insert);

        InsertCommandRequest sent = code.Requests.Select(item => item.Request).OfType<InsertCommandRequest>().Single();
        Assert.AreEqual(("/t/A.cs", 7, 3, TestCommand.Click), (sent.Path, sent.Line, sent.Column, sent.Step.Command));
        CollectionAssert.AreEqual(
            new[] { new ScreenScope("Confirmation", true), new ScreenScope("Outer", false), new ScreenScope("Inner", false) }, sent.Step.Scopes.ToArray());
        Assert.AreEqual((Strings.ScreenInserted, "/t/A.cs"), (model.Message, shell.Applied.Single().Path));

        answers[ProtocolInfo.InsertCommandMethod] = _ => new EditResult(EditRefusal.WrongStep, []);
        await RunAsync(model.Insert);
        Assert.AreEqual(Strings.Get("EditWrongStep"), model.Message);
        model.Selector = null!;
        await RunAsync(model.Insert);
        Assert.AreEqual(Strings.InspectorChooseCommand, model.Message);
    }

    [TestMethod]
    public async Task AControlWithoutSelectorAsksForAnId()
    {
        answers[ProtocolInfo.ScreenChildrenMethod] = _ => new ScreenChildrenResult([], false, false);
        answers[ProtocolInfo.InspectMethod] = _ => new InspectionResult(
            new ControlDetail
            {
                Control = new ScreenControl { Id = "p", Type = "Edit", AutomationId = "P", IsPassword = true, IsOffscreen = true },
                IsReadOnly = true,
            },
            [], []);
        InspectorModel model = await OpenAsync();
        await RunAsync(model.Select, "p");
        Assert.AreEqual("No selector is unique. Edit #P needs an AutomationId in the application.", model.NoSelector);
        StringAssert.Contains(model.Details, "disabled, outside the visible area, read-only, password field");
        StringAssert.Contains(model.Details, "Name: (none)");

        answers[ProtocolInfo.InspectMethod] = _ => new InspectionResult(null, [], []);
        await RunAsync(model.Select, "p");
        Assert.AreEqual((Strings.ControlRemoved, ""), (model.Message, model.Details));
    }

    [TestMethod]
    public async Task ThePictureStaysInMemory()
    {
        answers[ProtocolInfo.PictureMethod] = _ => new PictureResult(null);
        answers[ProtocolInfo.ScreenChildrenMethod] = _ => new ScreenChildrenResult([], false, false);
        answers[ProtocolInfo.InspectMethod] = _ => Inspection(Control("a1", "Button", "Save"));
        InspectorModel model = await OpenAsync();
        await RunAsync(model.ShowPicture);
        Assert.AreEqual(Strings.InspectorNoPicture, model.Message);

        answers[ProtocolInfo.PictureMethod] = _ => new PictureResult([1, 2]);
        await RunAsync(model.ShowPicture);
        await RunAsync(model.Select, "a1");
        await RunAsync(model.ShowPicture);

        CollectionAssert.AreEqual(new[] { "Registration", "Registration" }, shell.Pictures.Select(item => item.Title).ToArray());
        StringAssert.StartsWith(shell.Pictures[1].Description, "Button \"Save\". Password fields");
        PictureRequest sent = (PictureRequest)screen.Requests.Last(item => item.Method == ProtocolInfo.PictureMethod).Request;
        Assert.AreEqual(("a1", "#Salary"), (sent.Control, sent.Masks.Single()));
    }

    [TestMethod]
    public async Task PickingCanBeCancelled()
    {
        InspectorModel model = await OpenAsync();
        await RunAsync(model.StopPicking);
        using RecorderModel recorder = new(Service, shell, caret);
        await RunAsync(recorder.StopPicking);
        screen.Answer = async (_, _, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new PickResult(null);
        };
        Task pick = RunAsync(model.Pick);
        Assert.IsTrue(model.IsPicking);
        await RunAsync(model.StopPicking);
        await pick;
        Assert.IsFalse(model.IsPicking);

        screen.Answer = (_, _, _) => Task.FromResult<object>(new PickResult(null));
        await RunAsync(model.Pick);
        Assert.IsEmpty(shell.Reported);
    }

    [TestMethod]
    [DataRow((int)HostFailure.RuntimeMissing, null, "ScreenRuntimeMissing", false)]
    [DataRow((int)HostFailure.RestartLimitReached, null, "ScreenStopped", true)]
    [DataRow((int)HostFailure.Rejected, ProtocolErrorCodes.WindowGone, "ScreenGone", false)]
    [DataRow((int)HostFailure.Rejected, ProtocolErrorCodes.NoRecording, "RecorderLost", false)]
    [DataRow((int)HostFailure.Rejected, ProtocolErrorCodes.ScreenStalled, "ScreenStalled", true)]
    [DataRow((int)HostFailure.Rejected, ProtocolErrorCodes.SecretValue, "RecorderSecret", false)]
    public async Task AFailureBecomesATextWithItsAction(int failure, int? errorCode, string text, bool canRestart)
    {
        InspectorModel model = await OpenAsync();
        answers[ProtocolInfo.ScreenChildrenMethod] = _ => throw new HostUnavailableException((HostFailure)failure, "x") { ErrorCode = errorCode };
        await RunAsync(model.RefreshTree);

        Assert.AreEqual((Strings.Get(text), canRestart), (model.Message, model.CanRestart));
        answers[ProtocolInfo.ScreenChildrenMethod] = _ => throw new HostUnavailableException(HostFailure.Rejected, "x");
        await RunAsync(model.RefreshTree);
        Assert.HasCount(1, shell.Reported);
        answers[ProtocolInfo.ScreenChildrenMethod] = _ => throw new HostUnavailableException(HostFailure.Rejected, "x") { ErrorCode = -1 };
        await RunAsync(model.RefreshTree);
        Assert.HasCount(2, shell.Reported);
        answers[ProtocolInfo.ScreenChildrenMethod] = _ => new ScreenChildrenResult([], false, false);
        await RunAsync(model.RefreshTree);
        Assert.IsFalse(model.CanRestart);
        model.SelectedWindow = string.Empty;
        Assert.AreEqual(Strings.ScreenChoose, model.Message);
    }

    [TestMethod]
    public async Task RestartReadsTheWindowsAgain()
    {
        int restarts = 0;
        FakeHost host = new(() =>
        {
            restarts++;
            return Task.FromResult(new InitializeResult { ProtocolVersion = "1", HostVersion = "1", RuntimeVersion = "10" });
        });
        await using InspectorHost owner = new(host);
        InspectorService service = new(owner, new HostService(code, new FakeSolutions(new SolutionInfo(null, []))), shell);
        await service.RestartAsync(TestContext.CancellationToken);
        Assert.AreEqual((1, 1), (restarts, host.Restarts));

        SolutionCloseWatcher watcher = new(code, owner);
        watcher.Track("/a.sln");
        await watcher.OnSolutionChangedAsync("/b.sln");
        Assert.AreEqual(1, host.Stops);
    }

    [TestMethod]
    [DataRow(SelectorStatus.Found, "SelectorFound")]
    [DataRow(SelectorStatus.Waiting, "SelectorWaiting")]
    [DataRow(SelectorStatus.ScopeMissing, "SelectorScopeMissing")]
    [DataRow(SelectorStatus.ScopeAmbiguous, "SelectorScopeAmbiguous")]
    [DataRow(SelectorStatus.Invalid, "SelectorInvalid")]
    public void EveryAnswerHasItsText(SelectorStatus status, string text) =>
        Assert.AreEqual(Strings.Get(text), ScreenTexts.Result(new SelectorResult(status, [])));

    [TestMethod]
    public void ThePlaceOfAControlLeavesOutPanelsWithoutAName()
    {
        ScreenControl button = new() { Id = "b", Type = "Button", Name = "Save", AutomationId = "", IsEnabled = true };
        ControlDetail detail = new() { Control = button, Ancestors = [button with { Name = "A" }, button with { Name = "" }, button with { Name = "", AutomationId = "B" }] };

        string[] lines = ScreenTexts.Details(detail).Split(Environment.NewLine);

        Assert.AreEqual(
            Strings.DetailPanel + ": Button \"A\" \u203A Button #B",
            lines.Single(line => line.StartsWith(Strings.DetailPanel + ": ", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void EveryReasonIsTranslated()
    {
        foreach (string name in new[] { "en", "pt-BR" })
        {
            CultureInfo.CurrentUICulture = new CultureInfo(name);
            Assert.IsTrue(Enum.GetValues<EditRefusal>().Skip(1).Select(ScreenTexts.Explain).All(text => text.Length > 0));
            Assert.IsTrue(Enum.GetValues<DoubtReason>().Select(ScreenTexts.Explain).All(text => text.Length > 0));
            Assert.IsTrue(Enum.GetValues<SelectorWarning>().All(item => ScreenTexts.Warnings([item]).Length > 0));
        }
    }

    [TestMethod]
    public async Task ARecordingBecomesATest()
    {
        RecordedStep fill = new() { Number = 1, Command = TestCommand.Fill, Selector = "#Name", NeedsValue = true };
        RecordedStep secret = new() { Number = 2, Command = TestCommand.Fill, Selector = "#Pin", NeedsValue = true, IsSecret = true };
        RecordedStep click = new() { Number = 3, Command = TestCommand.Click, Selector = "Save", Scopes = [new ScreenScope("Address", false)] };
        RecordedStep check = new() { Number = 4, Command = TestCommand.ShouldDisplay, Selector = "#Notice" };
        RecordingState now = new(true, [], []);
        TaskCompletionSource read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        answers[ProtocolInfo.StartRecordingMethod] = _ => now;
        answers[ProtocolInfo.ReadRecordingMethod] = _ =>
        {
            // The recorder asks again only after it showed the last answer.
            if (now.Steps.Count > 0 && Interlocked.Increment(ref reads) == 2)
            {
                read.SetResult();
            }

            return now;
        };
        answers[ProtocolInfo.StopRecordingMethod] = _ => now with { IsActive = false };
        answers[ProtocolInfo.IncludeValueMethod] = _ => fill with { NeedsValue = false, Argument = "Ana" };
        answers[ProtocolInfo.PickMethod] = _ => new PickResult("n");
        answers[ProtocolInfo.AddCheckMethod] = _ => now = now with { Steps = [.. now.Steps, check], HasCheck = true };
        answers[ProtocolInfo.WriteTestMethod] = _ => new WriteTestResult(EditRefusal.None, "code", "definitions", ["I save"]);
        answers[ProtocolInfo.InsertTestMethod] = _ => new EditResult(EditRefusal.None, [new FileEditInfo { Path = "/t/A.cs", OriginalText = "", Edits = [] }]);

        using RecorderModel model = new(Service, shell, caret, TimeSpan.FromMilliseconds(5));
        await model.OpenAsync(TestContext.CancellationToken);
        await RunAsync(model.Start);
        Assert.IsFalse(model.IsRecording);
        await RunAsync(model.AddCheck);
        Assert.AreEqual(Strings.RecorderStartFirst, model.Message);
        model.SelectedWindow = "w1";
        await RunAsync(model.Start);
        Assert.AreEqual((true, "Recording \"Registration\". Only this window and its dialogs are observed."), (model.IsRecording, model.Notice));

        now = new RecordingState(true, [fill, secret, click], []);
        await read.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
        CollectionAssert.AreEqual(
            new[] { "1. Fill \"#Name\"|" + Strings.RecorderValueHidden + "|True", "2. Fill \"#Pin\"|" + Strings.RecorderSecret + "|False", "3. Click Within(\"Address\") \u203A \"Save\"||False" },
            model.Steps.Select(row => $"{row.Text}|{row.Value}|{row.CanInclude}").ToArray());

        RecordedRow shown = model.Steps[2];
        now = now with { Steps = [fill, secret, click with { Scopes = [new ScreenScope("Home", false)] }] };
        await RunAsync(model.Stop);
        Assert.AreNotSame(shown, model.Steps[2]);
        Assert.AreEqual((false, "", Strings.RecorderNoCheck), (model.IsRecording, model.Notice, model.Message));
        await RunAsync(model.Stop);

        await RunAsync(model.Start);
        await RunAsync(model.AddCheck);
        await RunAsync(model.Stop);
        Assert.AreEqual((4, ""), (model.Steps.Count, model.Message));
        await RunAsync(model.Include);
        await RunAsync(model.Include, "1");
        Assert.AreEqual(("Ana", false), (model.Steps[0].Value, model.Steps[0].CanInclude));

        await RunAsync(model.Insert);
        await RunAsync(model.Write);
        Assert.AreEqual(Strings.InspectorNoCursor, model.Message);
        model.Style = "Gherkin";
        await RunAsync(model.Write);
        Assert.AreEqual(Strings.RecorderNoFeature, model.Message);
        caret.Set(new SourcePosition("/t/A.feature", 3, 1));
        (model.CaseId, model.Title) = ("REG-001", "Save address");
        await RunAsync(model.Write);
        Assert.AreEqual((true, "code", "definitions", Strings.RecorderReused.Replace("{0}", "I save")), (model.HasPreview, model.Code, model.Definitions, model.Reused));
        WriteTestRequest written = code.Requests.Select(item => item.Request).OfType<WriteTestRequest>().Single();
        Assert.AreEqual(("Registration", "REG-001", "Save address", "Ana"), (written.Window, written.CaseId, written.Title, written.Steps[0].Argument));

        model.Code = "changed";
        await RunAsync(model.Insert);
        Assert.AreEqual((false, Strings.ScreenInserted), (model.HasPreview, model.Message));
        InsertTestRequest inserted = code.Requests.Select(item => item.Request).OfType<InsertTestRequest>().Single();
        Assert.AreEqual(new InsertTestRequest("/t/A.feature", 3, TestStyle.Gherkin, "changed", "definitions"), inserted);

        shell.CanApply = false;
        await RunAsync(model.Write);
        await RunAsync(model.Insert);
        Assert.IsTrue(model.HasPreview);
        Func<object, object> accepted = answers[ProtocolInfo.InsertTestMethod];
        answers[ProtocolInfo.InsertTestMethod] = _ => new EditResult(EditRefusal.ScopedCheck, []);
        await RunAsync(model.Insert);
        Assert.AreEqual((true, Strings.Get("EditScopedCheck")), (model.HasPreview, model.Message));
        answers[ProtocolInfo.InsertTestMethod] = accepted;
        now = now with { HasCheck = false };
        await RunAsync(model.Start);
        Assert.IsFalse(model.HasPreview);
        await RunAsync(model.Stop);
        await RunAsync(model.Write);
        Assert.AreEqual((true, Strings.RecorderNoCheck), (model.HasPreview, model.Message));
        answers[ProtocolInfo.WriteTestMethod] = _ => new WriteTestResult(EditRefusal.ScopedCheck, "", "", []);
        await RunAsync(model.Write);
        Assert.AreEqual((false, Strings.Get("EditScopedCheck")), (model.HasPreview, model.Message));
    }

    /// <summary>The recording is read all the time, and new lines would lose the selection of the user.</summary>
    [TestMethod]
    public async Task TheSameStepsKeepTheirLines()
    {
        RecordingDoubt doubt = new(TestCommand.Select, "Country", DoubtReason.NotByPerson);
        answers[ProtocolInfo.StartRecordingMethod] = _ => new RecordingState(true, [Step()], [doubt]);
        answers[ProtocolInfo.StopRecordingMethod] = _ => new RecordingState(false, [Step()], [doubt]);
        using RecorderModel model = new(Service, shell, caret, TimeSpan.FromMinutes(1));
        await model.OpenAsync(TestContext.CancellationToken);
        model.SelectedWindow = "w1";
        await RunAsync(model.Start);
        RecordedRow line = model.Steps.Single();
        Assert.AreEqual("Select Country: the application changed it, not a person.", model.Doubts.Single());

        await RunAsync(model.Stop);

        Assert.AreSame(line, model.Steps.Single());

        static RecordedStep Step() => new()
        {
            Number = 1, Command = TestCommand.Select, Selector = "Country", Scopes = [new ScreenScope("Address", false)], Argument = "Brazil",
        };
    }

    private int reads;

    [TestMethod]
    public async Task ALostRecordingKeepsItsSteps()
    {
        RecordedStep click = new() { Number = 1, Command = TestCommand.Click, Selector = "Save" };
        answers[ProtocolInfo.StartRecordingMethod] = _ => new RecordingState(true, [click], []);
        answers[ProtocolInfo.ReadRecordingMethod] = _ => throw new HostUnavailableException(HostFailure.Rejected, "x") { ErrorCode = ProtocolErrorCodes.NoRecording };
        using RecorderModel model = new(Service, shell, caret, TimeSpan.FromMilliseconds(5));
        await model.OpenAsync(TestContext.CancellationToken);
        model.SelectedWindow = "w1";
        await RunAsync(model.Start);
        for (int attempt = 0; model.IsRecording; attempt++)
        {
            Assert.IsLessThan(500, attempt);
            await Task.Delay(10, TestContext.CancellationToken);
        }

        Assert.AreEqual((Strings.RecorderLost, 1), (model.Message, model.Steps.Count));

        RecorderModel slow = new(Service, shell, caret);
        await slow.OpenAsync(TestContext.CancellationToken);
        slow.SelectedWindow = "w1";
        await RunAsync(slow.Start);
        var working = screen.Answer;
        screen.Answer = async (_, _, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return true;
        };
        Task adding = RunAsync(slow.AddCheck);
        Assert.IsTrue(slow.IsPicking);
        await RunAsync(slow.StopPicking);
        await adding;
        Assert.AreEqual((true, false), (slow.IsRecording, slow.IsPicking));
        screen.Answer = (_, _, _) => throw new HostUnavailableException(HostFailure.Rejected, "x") { ErrorCode = ProtocolErrorCodes.WindowGone };
        await RunAsync(slow.AddCheck);
        Assert.AreEqual((false, Strings.ScreenGone), (slow.IsRecording, slow.Message));

        slow.Dispose();

        using RecorderModel last = new(Service, shell, caret);
        screen.Answer = working;
        await last.OpenAsync(TestContext.CancellationToken);
        last.SelectedWindow = "w1";
        await RunAsync(last.Start);
        screen.Answer = (_, _, _) => throw new HostUnavailableException(HostFailure.Rejected, "x");
        await RunAsync(last.AddCheck);
        Assert.IsTrue(last.IsRecording);
        screen.Answer = (_, _, _) => throw new HostUnavailableException(HostFailure.Rejected, "x") { ErrorCode = ProtocolErrorCodes.NoRecording };
        await RunAsync(last.AddCheck);
        Assert.AreEqual((false, Strings.RecorderLost), (last.IsRecording, last.Message));
        screen.Answer = working;
        await RunAsync(last.Start);
        Assert.IsTrue(last.IsRecording);
        screen.Answer = (_, _, _) => throw new HostUnavailableException(HostFailure.Rejected, "x") { ErrorCode = ProtocolErrorCodes.ScreenStalled };
        await RunAsync(last.AddCheck);
        Assert.AreEqual((false, Strings.ScreenStalled), (last.IsRecording, last.Message));
    }

    [TestMethod]
    public async Task TheRestartOfTheWindowListsTheWindows()
    {
        InspectorModel model = await OpenAsync();
        int restarts = 0;
        screen.Connect = isRestart =>
        {
            restarts += isRestart ? 1 : 0;
            return new InitializeResult { ProtocolVersion = "1", HostVersion = "1", RuntimeVersion = "10" };
        };
        model.Windows.Clear();
        await RunAsync(model.Restart);

        Assert.AreEqual((1, 2, "w1", ""), (restarts, model.Windows.Count, model.SelectedWindow, model.Message));
    }

    [TestMethod]
    public async Task ASuggestionKeepsItsScopesUntilTheUserChangesThem()
    {
        ScreenControl button = Control("b", "Button", "Yes");
        ScreenScope dialog = new("Confirm", true);
        ScreenScope panel = new("A > B", false);
        answers[ProtocolInfo.PickMethod] = _ => new PickResult("b");
        answers[ProtocolInfo.InspectMethod] = _ => new InspectionResult(
            new ControlDetail { Control = button, Ancestors = [] }, [new SelectorSuggestion("Yes", [dialog, panel], [])], ["Click"]);
        answers[ProtocolInfo.TestSelectorMethod] = _ => new SelectorResult(SelectorStatus.Found, [button]);
        InspectorModel model = await OpenAsync();
        await RunAsync(model.Pick);
        Assert.AreEqual(("Yes", "Confirm"), (model.Selector, model.Dialog));
        Assert.AreEqual("InDialog(\"Confirm\") \u203A Within(\"A > B\") \u203A \"Yes\"", ScreenTexts.Selector("Yes", [dialog, panel]));

        await RunAsync(model.Test);
        CollectionAssert.AreEqual(new[] { dialog, panel }, Sent());
        model.Panels = string.Empty;
        await RunAsync(model.Test);
        CollectionAssert.AreEqual(new[] { dialog }, Sent());
        model.Dialog = null!;
        await RunAsync(model.Test);
        Assert.IsEmpty(Sent());
        model.Selector = "No";
        await RunAsync(model.Test);
        Assert.IsEmpty(Sent());
        model.Command = null!;
        await RunAsync(model.Insert);
        Assert.AreEqual(Strings.InspectorChooseCommand, model.Message);

        ScreenScope[] Sent() => [.. ((SelectorRequest)screen.Requests.Last(item => item.Method == ProtocolInfo.TestSelectorMethod).Request).Scopes];
    }

    [TestMethod]
    public async Task ARecordingWithoutStepsIsExplained()
    {
        answers[ProtocolInfo.StartRecordingMethod] = answers[ProtocolInfo.StopRecordingMethod] = _ => new RecordingState(true, [], []);
        answers[ProtocolInfo.ReadRecordingMethod] = _ => throw new HostUnavailableException(HostFailure.Rejected, "x");
        using RecorderModel model = new(Service, shell, caret, TimeSpan.FromMilliseconds(5));
        await model.OpenAsync(TestContext.CancellationToken);
        model.SelectedWindow = "w1";
        await RunAsync(model.Start);
        for (int attempt = 0; model.IsRecording; attempt++)
        {
            Assert.IsLessThan(500, attempt);
            await Task.Delay(10, TestContext.CancellationToken);
        }

        Assert.AreEqual(Strings.RecorderLost, model.Message);
        using RecorderModel slow = new(Service, shell, caret);
        await slow.OpenAsync(TestContext.CancellationToken);
        slow.SelectedWindow = "w1";
        await RunAsync(slow.Start);
        await RunAsync(slow.Stop);
        Assert.AreEqual(Strings.EditNothingRecorded, slow.Message);

        // A list and a text box can give null while the window closes.
        (string check, string style) = (slow.Check, slow.Style);
        (slow.Check, slow.Style, slow.CaseId, slow.Title, slow.Code, slow.Definitions) = (null!, null!, null!, null!, null!, null!);
        Assert.AreEqual((check, style, "", "", "", ""), (slow.Check, slow.Style, slow.CaseId, slow.Title, slow.Code, slow.Definitions));
    }

    private static ScreenControl Control(string id, string type, string name, bool hasChildren = false) =>
        new() { Id = id, Type = type, Name = name, HasChildren = hasChildren, IsEnabled = true };

    private static InspectionResult Inspection(ScreenControl control, params ScreenControl[] ancestors) =>
        new(new ControlDetail { Control = control, Ancestors = ancestors }, [new SelectorSuggestion("Save", [], [])], ["Click"]);

    private static string[] Lines(InspectorModel model) => [.. model.Rows.Select(row => $"{row.Expander} {row.Text}")];

    private Task RunAsync(AsyncCommand command, object? parameter = null) =>
        ((IAsyncCommand)command).ExecuteAsync(parameter, null!, TestContext.CancellationToken);

    private async Task<InspectorModel> OpenAsync(string window = "w1")
    {
        InspectorModel model = new(Service, shell, caret);
        await model.OpenAsync(TestContext.CancellationToken);
        model.SelectedWindow = window;
        return model;
    }
}
