#pragma warning disable VSEXTPREVIEW_LSP, VSEXTPREVIEW_CODELENS, VSEXTPREVIEW_TAGGERS // The extension uses these previews. docs/architecture.md records the risk.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.Editor;
using Microsoft.VisualStudio.RpcContracts.Editor;
using Microsoft.VisualStudio.RpcContracts.LanguageServerProvider;
using Microsoft.VisualStudio.RpcContracts.OpenDocument;
using Microsoft.VisualStudio.RpcContracts.UnifiedSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Cases;
using TalosStep.VisualStudio.Configuration;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.InProc;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Tests;

/// <summary>What the user does in the editor and in the menus, with a simulated Visual Studio behind the real API.</summary>
[TestClass]
public sealed class ShellEditorTests
{
    private const string Text = "Feature: Audit\n@A-1\nScenario: save\nGiven ready\n";
    private const string Code = "class S\n{\n    void Bind()\n    {\n        Define(\"ready\", a => b);\n    }\n}\n";
    private static readonly string Feature = FakeStudio.PathOf("Audit.feature");
    private static readonly string Steps = FakeStudio.PathOf("Steps.cs");
    private static readonly string Project = FakeStudio.PathOf("App.Tests.csproj");
    private readonly CultureInfo language = CultureInfo.CurrentUICulture;
    private readonly FakeStudio studio = new();
    private readonly ConcurrentDictionary<string, object> answers = new();
    private readonly ConcurrentQueue<object[]> tags = new();
    private bool isRequesting;

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    private RunRequest[] Runs => [.. studio.Host.Requests.Where(item => item.Method == ProtocolInfo.StartRunMethod).Select(item => (RunRequest)item.Request)];

    [TestInitialize]
    public void Prepare()
    {
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        studio.UseTalosStep();
        studio.Settings["talosStep.warnBeforeRun"] = (SettingValueType.Boolean, "false");
        studio.Settings["talosStep.explainBreakpoints"] = (SettingValueType.Boolean, "false");
        studio.Answers["ITextViewTaggerClientContract.UpdateTagsAsync"] = arguments =>
        {
            // The library first answers each request with nothing. It uses the list again after the call.
            if (isRequesting)
            {
                return null;
            }

            tags.Enqueue([.. ((System.Collections.IEnumerable)arguments[2]!).Cast<object>()]);
            return null;
        };
        studio.Host.Answer = async (method, _, token) =>
        {
            if (method == ProtocolInfo.RunChangesMethod)
            {
                await Task.Delay(Timeout.Infinite, token);
            }

            return answers.TryGetValue(method, out object? answer) ? answer is Exception failure ? throw failure : answer : true;
        };
        answers[ProtocolInfo.StartRunMethod] = new RunInfo { Id = "r1", ProjectFile = Project, CaseIds = ["A-1"], State = RunState.Running };
        answers[ProtocolInfo.ScreenWindowsMethod] = new ScreenWindowList([]);
        answers[ProtocolInfo.ListMasksMethod] = new MaskList([], true);
        answers[ProtocolInfo.ListWindowsMethod] = new WindowListResult { Titles = [] };
        answers[ProtocolInfo.ReadSettingsMethod] = new SettingsResult { Settings = [], UnknownKeys = [] };
    }

    [TestCleanup]
    public async Task Restore()
    {
        CultureInfo.CurrentUICulture = language;
        await studio.DisposeAsync();
    }

    [TestMethod]
    public async Task EachCommandOpensItsWindow()
    {
        await ExecuteAsync<OpenCasesCommand>();
        await ExecuteAsync<OpenRunCommand>();
        await ExecuteAsync<OpenEvidenceCommand>();
        await ExecuteAsync<OpenInspectorCommand>();
        await ExecuteAsync<OpenRecorderCommand>();

        CollectionAssert.AreEqual(new[] { "CasesWindow", "RunWindow", "EvidenceWindow", "InspectorWindow", "RecorderWindow" }, studio.Windows);
        Assert.IsTrue(studio.HasFocus);
        Assert.AreEqual(2, studio.Host.Requests.Count(item => item.Method == ProtocolInfo.ScreenWindowsMethod));
        Assert.IsEmpty(studio.Prompts);
    }

    [TestMethod]
    public async Task WindowsTellTheirModelsWhenTheyAreVisible()
    {
        answers[ProtocolInfo.ListCasesMethod] = Cases(failed: false);
        CasesWindow cases = studio.Create<CasesWindow>();
        await cases.OnShowAsync(Token);
        await UntilAsync(() => studio.Get<CasesModel>().Rows.Count > 0);
        await cases.OnHideAsync(Token);
        Assert.IsFalse((bool)typeof(CasesModel).GetField("isVisible", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(studio.Get<CasesModel>())!);

        EvidenceWindow evidence = studio.Create<EvidenceWindow>();
        await evidence.OnShowAsync(Token);
        await evidence.OnHideAsync(Token);
        Assert.IsEmpty(studio.Prompts);
    }

    [TestMethod]
    public async Task TheMenuRunsTheCases()
    {
        answers[ProtocolInfo.ListCasesMethod] = Cases(failed: true);
        await ExecuteAsync<RunAllCommand>();
        await ExecuteAsync<RunFailedCommand>();
        await studio.Create<RunFileCommand>().ExecuteCommandAsync(studio.Context(("Shell.ActiveSelectionUri", new Uri(Feature).AbsoluteUri)), Token);
        studio.Open(Feature, Text, Text.IndexOf("Given", StringComparison.Ordinal));
        await ExecuteAsync<RunHereCommand>();
        await ExecuteAsync<DebugHereCommand>();
        studio.View = null;
        await ExecuteAsync<RunHereCommand>();
        await ExecuteAsync<StopRunCommand>();

        Assert.IsEmpty(studio.Prompts);
        RunRequest[] runs = Runs;
        Assert.HasCount(5, runs);
        CollectionAssert.AreEqual(new[] { "A-1", "A-2" }, runs[0].CaseIds.ToArray());
        CollectionAssert.AreEqual(new[] { "A-2" }, runs[1].CaseIds.ToArray());
        Assert.AreEqual((Feature, null, false), (runs[2].FeaturePath, runs[2].Line, runs[2].IsDebug));
        Assert.AreEqual((Feature, 4, false), (runs[3].FeaturePath, runs[3].Line, runs[3].IsDebug));
        Assert.AreEqual((Feature, 4, true), (runs[4].FeaturePath, runs[4].Line, runs[4].IsDebug));
        Assert.AreEqual("r1", ((RunReference)studio.Host.Requests.Single(item => item.Method == ProtocolInfo.StopRunMethod).Request).RunId);
    }

    [TestMethod]
    public async Task TheNewProjectDialogClosesByItselfOrByTheUser()
    {
        await ExecuteAsync<NewProjectCommand>();
        Assert.HasCount(1, studio.Calls.Where(call => call.Name.Contains("Dialog", StringComparison.Ordinal)));
        string dialog = studio.Calls.Single(call => call.Name.Contains("Dialog", StringComparison.Ordinal)).Name;
        studio.Answers[dialog] = _ => throw new OperationCanceledException();
        await ExecuteAsync<NewProjectCommand>();
        Assert.IsEmpty(studio.Prompts);

        studio.Answers[dialog] = _ => throw new InvalidOperationException();
        await ExecuteAsync<NewProjectCommand>();
        Assert.AreEqual(Strings.UnexpectedError, studio.Prompts.Single());
    }

    [TestMethod]
    public async Task TheSettingsOfAProjectOpen()
    {
        string folder = Directory.CreateTempSubdirectory("talos").FullName;
        try
        {
            string[] files = [.. new[] { "a", "b" }.Select(name => Path.Combine(Directory.CreateDirectory(Path.Combine(folder, name)).FullName, "talosstep.json"))];
            studio.Projects = JsonSerializer.Serialize(new { Items = files.Select(file => new { Path = Path.Combine(Path.GetDirectoryName(file)!, "P.csproj") }) });
            await ExecuteAsync<SettingsCommand>();
            Assert.AreEqual(Strings.SettingsNoFile, studio.Prompts.Single());

            await File.WriteAllTextAsync(files[0], "{}", Token);
            await ExecuteAsync<SettingsCommand>();
            Assert.AreEqual(files[0], studio.Get<SettingsModel>().Path);

            await File.WriteAllTextAsync(files[1], "{}", Token);
            await ExecuteAsync<SettingsCommand>();
            Assert.HasCount(1, studio.Windows);
            studio.Choices.Enqueue(files[1]);
            await ExecuteAsync<SettingsCommand>();
            Assert.AreEqual(files[1], studio.Get<SettingsModel>().Path);

            await studio.Create<FileSettingsCommand>().ExecuteCommandAsync(studio.Context(("Shell.ActiveSelectionUri", new Uri(files[0]).AbsoluteUri)), Token);
            Assert.AreEqual(files[0], studio.Get<SettingsModel>().Path);
            Assert.HasCount(3, studio.Windows);
            Assert.IsTrue(studio.HasFocus);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public async Task UsagesOfADefinitionAreListed()
    {
        await ExecuteAsync<FindUsagesCommand>();
        Assert.IsEmpty(studio.Prompts);
        studio.Open(Steps, Code, Code.IndexOf("ready", StringComparison.Ordinal));
        answers[ProtocolInfo.ListUsagesMethod] = Usages(true, Definition("ready", 5, Usage("A-1", 3), Usage("A-2", 9)));
        await ExecuteAsync<FindUsagesCommand>();

        Assert.AreEqual("UsageWindow", studio.Windows.Single());
        Assert.IsTrue(studio.HasFocus);
        UsageListData list = studio.Get<UsageListData>();
        Assert.AreEqual(Strings.UsagesPartial, list.Message);
        Assert.AreEqual(Strings.UsagesTitle, list.ListText);
        UsageItem item = list.Items.Single();
        Assert.IsFalse(item.Children[0].Open.CanExecute);
        await item.Children[0].Open.ExecuteAsync(null, studio.Context(), Token);
        Assert.AreEqual(0, studio.Count("IDocumentService.OpenDocumentAsync"));
        UsageItem step = item.Children[0].Children[0].Children[0];
        StringAssert.Contains(step.Text, "ready");
        await step.Open.ExecuteAsync(null, studio.Context(), Token);
        object?[] opened = studio.Calls.Single(call => call.Name == "IDocumentService.OpenDocumentAsync").Arguments;
        OpenDocumentOptions options = (OpenDocumentOptions)opened[1]!;
        Microsoft.VisualStudio.RpcContracts.Utilities.Range expected = new(3, 6, 3, 6);
        Assert.AreEqual((expected, expected, true, true), (options.Selection, options.EnsureVisible, options.IsPreview, options.Activate));

        await ExecuteAsync<GoToGherkinCommand>();
        Assert.HasCount(2, studio.Windows);
        answers[ProtocolInfo.ListUsagesMethod] = Usages(false, Definition("ready", 5, Usage("A-1", 3)));
        await ExecuteAsync<GoToGherkinCommand>();
        Assert.AreEqual(2, studio.Count("IDocumentService.OpenDocumentAsync"));
        answers[ProtocolInfo.ListUsagesMethod] = Usages(false, Definition("ready", 5));
        await ExecuteAsync<GoToGherkinCommand>();
        await ExecuteAsync<FindUsagesCommand>();
        Assert.AreEqual(string.Empty, list.Message);
        answers[ProtocolInfo.ListUsagesMethod] = Usages(false);
        await ExecuteAsync<FindUsagesCommand>();
        answers[ProtocolInfo.ListUsagesMethod] = new InvalidOperationException();
        await ExecuteAsync<FindUsagesCommand>();
        CollectionAssert.AreEqual(new[] { Strings.NotUsed, Strings.NoDefinition, Strings.UnexpectedError }, studio.Prompts);
        answers[ProtocolInfo.ListUsagesMethod] = new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => ExecuteAsync<FindUsagesCommand>());
    }

    /// <summary>Two definitions share a line, so the column of the caret decides. The first one ends before column 20.</summary>
    [TestMethod]
    [DataRow(19, "second")]
    [DataRow(18, "first")]
    public async Task TheCaretChoosesTheDefinition(int offset, string text)
    {
        answers[ProtocolInfo.ListUsagesMethod] = Usages(false, DefinitionAt("first", 5, 9, 20), DefinitionAt("second", 5, 20, 33));
        studio.Open(Steps, Code, Code.IndexOf("        Define", StringComparison.Ordinal) + offset);

        await ExecuteAsync<FindUsagesCommand>();

        StringAssert.Contains(studio.Get<UsageListData>().Items.Single().Text, text);
    }

    [TestMethod]
    public async Task ASolutionWithoutTalosStepHasNoDefinitions()
    {
        studio.Projects = """{"Items":[]}""";
        studio.Open(Steps, Code);
        await ExecuteAsync<FindUsagesCommand>();
        Assert.AreEqual(Strings.NoTalosStep, studio.Prompts.Single());
        Assert.IsEmpty(studio.Host.Requests);
    }

    [TestMethod]
    public async Task ASentenceIsRenamedAfterTheUserConfirms()
    {
        studio.Open(Steps, Code, Code.IndexOf("        Define", StringComparison.Ordinal));
        answers[ProtocolInfo.ListUsagesMethod] = Usages(false, Definition("ready", 5), Definition("other", 5));
        await ExecuteAsync<RenameSentenceCommand>();
        answers[ProtocolInfo.ListUsagesMethod] = Usages(false, Definition(null, 5));
        await ExecuteAsync<RenameSentenceCommand>();
        CollectionAssert.AreEqual(new[] { Strings.OneDefinitionToRename, UsageText.Explain(RenameRefusal.NotLiteral) }, studio.Prompts);

        answers[ProtocolInfo.ListUsagesMethod] = Usages(false, Definition("ready", 5));
        await ExecuteAsync<RenameSentenceCommand>();
        studio.Choices.Enqueue("ready");
        await ExecuteAsync<RenameSentenceCommand>();
        Assert.IsFalse(studio.Host.Requests.Any(item => item.Method == ProtocolInfo.RenameSentenceMethod));

        answers[ProtocolInfo.RenameSentenceMethod] = new RenameSentenceResult { Refusal = RenameRefusal.Pattern, Files = [] };
        studio.Choices.Enqueue("done");
        await ExecuteAsync<RenameSentenceCommand>();
        Assert.AreEqual(UsageText.Explain(RenameRefusal.Pattern), studio.Prompts[^1]);

        answers[ProtocolInfo.RenameSentenceMethod] = new RenameSentenceResult
        {
            Refusal = RenameRefusal.None,
            Files = [new FileEditInfo { Path = Steps, OriginalText = Code, Edits = [new TextEditInfo(5, 17, 5, 22, "done")] }],
        };
        studio.Choices.Enqueue("done");
        await ExecuteAsync<RenameSentenceCommand>();
        StringAssert.Contains(studio.Prompts[^1], "Steps.cs");
        Assert.AreEqual(0, studio.Count("ITextDocumentEditor.Replace"));
        studio.Choices.Enqueue("done");
        studio.Choices.Enqueue(Strings.RenameAction);
        await ExecuteAsync<RenameSentenceCommand>();
        Assert.AreEqual("done", studio.Calls.Single(call => call.Name == "ITextDocumentEditor.Replace").Arguments[1]);

        // The solution closes while the user writes the new sentence.
        studio.Answers["IUserPromptService.ShowUserPromptWithConfigurationAsync"] = _ =>
        {
            studio.Projects = """{"Items":[]}""";
            studio.Get<TalosStep.VisualStudio.Activation.SolutionCloseWatcher>().OnSolutionChangedAsync("other").GetAwaiter().GetResult();
            return new Microsoft.VisualStudio.RpcContracts.Notifications.UserPromptResult(new Microsoft.VisualStudio.RpcContracts.Notifications.UserPromptOption("OK"));
        };
        await ExecuteAsync<RenameSentenceCommand>();
        Assert.AreEqual(Strings.NoTalosStep, studio.Prompts[^1]);
    }

    [TestMethod]
    public async Task OpenFilesAndTheCaretAreFollowed()
    {
        DocumentListener listener = studio.Create<DocumentListener>();
        ITextViewSnapshot view = studio.Open(Steps, Code, Code.IndexOf("Bind", StringComparison.Ordinal));
        studio.Get<UsageBoard>().Set(Steps, Usages(false));
        await listener.TextViewOpenedAsync(view, Token);
        await listener.TextViewOpenedAsync(view, Token);
        Assert.AreEqual(new SourcePosition(Steps, 3, 10), studio.Get<LastCaret>().Place);
        Assert.AreSame(view.Document, studio.Get<OpenSnapshots>().Find(Steps));

        ITextViewSnapshot moved = studio.Open(Steps, Code, 0);
        await listener.TextViewChangedAsync(new TextViewChangedArgs(view, moved, []), Token);
        Assert.AreEqual(new SourcePosition(Steps, 1, 1), studio.Get<LastCaret>().Place);
        Assert.AreSame(view.Document, studio.Get<OpenSnapshots>().Find(Steps));
        ITextViewSnapshot changed = studio.Open(Steps, "x", 1);
        await listener.TextViewChangedAsync(new TextViewChangedArgs(moved, changed, [new TextEdit(new TextRange(moved.Document, 0, 1), "x")]), Token);
        Assert.AreSame(changed.Document, studio.Get<OpenSnapshots>().Find(Steps));
        Assert.AreEqual("x", studio.Get<OpenDocuments>().Since(0).Changes.Single().Text);

        await listener.TextViewClosedAsync(changed, Token);
        Assert.IsNotNull(studio.Get<OpenSnapshots>().Find(Steps));
        await listener.TextViewClosedAsync(changed, Token);
        Assert.IsNull(studio.Get<OpenSnapshots>().Find(Steps));
        Assert.IsNull(studio.Get<UsageBoard>().Find(Steps));
    }

    [TestMethod]
    public async Task DefinitionsGetALens()
    {
        ITextViewSnapshot view = studio.Open(Steps, Code);
        answers[ProtocolInfo.ListUsagesMethod] = Usages(true, Definition("ready", 5, Usage("A-1", 3)), Definition("removed", 50));
        int lines = view.Document.Lines.Count;
        using TextViewTagger<CodeLensTag> tagger = await studio.Create<DefinitionTaggerProvider>().CreateTaggerAsync(view, Token);
        await RequestTagsAsync(tagger, null);
        await RequestTagsAsync(tagger, view.Document);
        Assert.HasCount(1, await TagsAsync(1));
        TaggedTrackingTextRange<CodeLensTag> tag = (await CreateTagsAsync(tagger, view.Document)).Single();
        Assert.AreEqual((Code.IndexOf("Define", StringComparison.Ordinal), "Define(\"ready\", a => b);".Length), (tag.Start, tag.Length));
        Assert.IsTrue(tag.Tag.DisplayBeforeCreatingCodeLenses);
        answers[ProtocolInfo.ListUsagesMethod] = Usages(true, Definition("ready", 5, Usage("A-1", 3)), Definition("last", lines), Definition("removed", lines + 1));
        Assert.HasCount(2, await CreateTagsAsync(tagger, view.Document));

        DefinitionLensProvider provider = studio.Create<DefinitionLensProvider>();
        string name = UsageQuery.Identify(studio.Get<UsageBoard>().Find(Steps)!).Keys.First();
        CodeElementContext place = Place(view.Document, 5, 5);
        using DefinitionLens lens = (DefinitionLens)(await provider.TryCreateCodeLensAsync(Element(DefinitionTagger.Kind, name), place, Token))!;
        Assert.AreEqual(UsageText.OfMethod(studio.Get<UsageBoard>().Find(Steps)!.Definitions.Take(1).ToArray()).Item1, (await lens.GetLabelAsync(place, Token)).Text);
        await lens.ExecuteAsync(place, studio.Context(), Token);
        Assert.AreEqual(Strings.UsagesPartial, studio.Get<UsageListData>().Message);
        using DefinitionLens unknown = new("other", studio.Get<UsageBoard>(), studio.Get<DefinitionCommands>());
        Assert.AreEqual(string.Empty, (await unknown.GetLabelAsync(place, Token)).Text);

        // The user can prefer one lens above the method.
        CodeElement method = Element(CodeElementKind.KnownValues.Method, "m");
        CodeElementContext body = Place(view.Document, 3, 6);
        Assert.IsNull(await provider.TryCreateCodeLensAsync(method, body, Token));
        Assert.IsNull(await provider.TryCreateCodeLensAsync(Element(CodeElementKind.KnownValues.Type, "t"), body, Token));
        studio.Settings[EditorOptions.LensOnMethodSetting] = (SettingValueType.Boolean, "true");
        Assert.IsNull(await provider.TryCreateCodeLensAsync(method, Place(view.Document, 1, 2), Token));
        Assert.IsNull(await provider.TryCreateCodeLensAsync(method, Place(view.Document, 6, 6), Token));
        Assert.IsNotNull(await provider.TryCreateCodeLensAsync(method, Place(view.Document, 5, 5), Token));
        using DefinitionLens above = (DefinitionLens)(await provider.TryCreateCodeLensAsync(method, body, Token))!;
        StringAssert.Contains((await above.GetLabelAsync(body, Token)).Text, "1");
        Assert.IsEmpty(await CreateTagsAsync(tagger, view.Document));

        studio.Get<UsageBoard>().Remove(Steps);
        Assert.AreEqual(string.Empty, (await above.GetLabelAsync(body, Token)).Text);
        await above.ExecuteAsync(body, studio.Context(), Token);
        Assert.AreEqual(string.Empty, studio.Get<UsageListData>().Message);
        studio.Projects = """{"Items":[]}""";
        await studio.Get<TalosStep.VisualStudio.Activation.SolutionCloseWatcher>().OnSolutionChangedAsync("other");
        studio.Clock.Now += NavigationService.MissingLifetime;
        Assert.IsEmpty(await CreateTagsAsync(tagger, view.Document));
    }

    [TestMethod]
    public async Task ScenariosGetTheirResultAndActions()
    {
        ITextViewSnapshot view = studio.Open(Feature, Text);
        answers[ProtocolInfo.ListResultsMethod] = new ResultListResult
        {
            Cases = [new CaseResultInfo("A-1", 3, new CaseResult(CaseOutcome.Passed, 1000)), new CaseResultInfo("A-8", view.Document.Lines.Count, null), new CaseResultInfo("A-9", 90, null)],
        };
        using TextViewTagger<CodeLensTag> tagger = await studio.Create<ScenarioTaggerProvider>().CreateTaggerAsync(view, Token);
        await RequestTagsAsync(tagger, view.Document);
        Assert.HasCount(1, await TagsAsync(1));
        RunMark[] marks = (RunMark[])studio.Calls.Single(call => call.Name == "IRunBridge.SetMarksAsync").Arguments[1]!;
        CollectionAssert.AreEqual(new[] { RunMarkState.Passed, RunMarkState.None, RunMarkState.None }, marks.Select(mark => mark.State).ToArray());

        TaggedTrackingTextRange<CodeLensTag>[] created = [.. await CreateTagsAsync(tagger, view.Document)];
        Assert.HasCount(2, created);
        TaggedTrackingTextRange<CodeLensTag> tag = created[0];
        Assert.AreEqual(Strings.NotRun, created[1].Tag.Properties![ScenarioTagger.ResultProperty]);
        Assert.AreEqual((Text.IndexOf("Scenario", StringComparison.Ordinal), "Scenario: save"), (tag.Start, tag.Tag.Description));
        Assert.IsTrue(tag.Tag.DisplayBeforeCreatingCodeLenses);

        CodeElement scenario = Element(ScenarioTagger.Kind, "A-1");
        CodeElement other = Element(CodeElementKind.KnownValues.Method, "m");
        CodeElementContext place = Place(view.Document, 3, 3, (ScenarioTagger.ResultProperty, "passed"), (ScenarioTagger.CasesProperty, "A-1\nA-2"));
        CodeElementContext empty = Place(view.Document, 3, 3);
        ICodeLensProvider[] providers = [studio.Create<ScenarioLensProvider>(), studio.Create<RunLensProvider>(), studio.Create<DebugLensProvider>()];
        List<string> labels = [];
        foreach (ICodeLensProvider provider in providers)
        {
            Assert.IsNull(await provider.TryCreateCodeLensAsync(other, place, Token));
            using CodeLens lens = (await provider.TryCreateCodeLensAsync(scenario, place, Token))!;
            labels.Add((await lens.GetLabelAsync(place, Token)).Text);
            labels.Add((await lens.GetLabelAsync(empty, Token)).Text);

            // Visual Studio refuses a lens that only derives from CodeLens.
            InvokableCodeLens action = Assert.IsInstanceOfType<InvokableCodeLens>(lens);
            await action.ExecuteAsync(empty, studio.Context(), Token);
            await action.ExecuteAsync(place, studio.Context(), Token);
        }

        CollectionAssert.AreEqual(new[] { "passed", string.Empty, Strings.RunAction, Strings.RunAction, Strings.DebugAction, Strings.DebugAction }, labels);
        CollectionAssert.AreEqual(new[] { false, true }, Runs.Select(run => run.IsDebug).ToArray());
        CollectionAssert.AreEqual(new[] { "A-1", "A-2" }, Runs[0].CaseIds.ToArray());

        // The run changed the state, so the tags are made again.
        await UntilAsync(() => studio.Count("IRunBridge.SetMarksAsync") > 1);
        studio.Projects = """{"Items":[]}""";
        await studio.Get<TalosStep.VisualStudio.Activation.SolutionCloseWatcher>().OnSolutionChangedAsync("other");
        studio.Clock.Now += NavigationService.MissingLifetime;
        Assert.IsEmpty(await CreateTagsAsync(tagger, view.Document));
    }

    [TestMethod]
    public async Task ClicksInTheMarginStartARun()
    {
        TaskCompletionSource<RunClick> second = new();
        int clicks = 0;
        studio.Answers["IRunBridge.WaitForClickAsync"] = _ => ++clicks == 1 ? new RunClick { Path = Feature, Line = 3 } : second.Task;
        MarginLink margin = studio.Get<MarginLink>();
        await margin.ShowAsync(Feature, [], Token);
        await margin.ShowAsync(Feature, [], Token);
        await UntilAsync(() => Runs.Length == 1);
        Assert.AreEqual((Feature, 3), (Runs[0].FeaturePath, Runs[0].Line));
        Assert.AreEqual(2, clicks);

        // The component fails, and the next change listens again.
        second.SetException(new InvalidOperationException());
        await UntilAsync(() => clicks == 2 && IsIdle(margin));
        studio.Answers["IRunBridge.WaitForClickAsync"] = _ => throw new InvalidOperationException();
        await margin.ShowAsync(Feature, [], Token);
        await UntilAsync(() => IsIdle(margin));

        studio.Answers["IRunBridge.SetMarksAsync"] = _ => throw new InvalidOperationException();
        await margin.ShowAsync(Feature, [], Token);
        studio.Answers["IRunBridge.SetMarksAsync"] = _ => throw new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => margin.ShowAsync(Feature, [], Token));
        studio.Answers["IRunBridge.SetMarksAsync"] = _ =>
        {
            // The component goes away between the marks and the clicks.
            studio.Missing.Add(typeof(IRunBridge));
            return null;
        };
        await margin.ShowAsync(Feature, [], Token);
        await UntilAsync(() => IsIdle(margin));
        await margin.ShowAsync(Feature, [], Token);
        Assert.IsTrue(IsIdle(margin));

        static bool IsIdle(MarginLink link) => (int)typeof(MarginLink).GetField("isListening", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(link)! == 0;
    }

    [TestMethod]
    public async Task TheLanguageServerFollowsTheSettings()
    {
        studio.Settings[EditorOptions.EnabledSetting] = (SettingValueType.Boolean, "false");
        using (GherkinLanguageServer early = studio.Create<GherkinLanguageServer>())
        {
            // Visual Studio can fail before it asks for the connection.
            await early.OnServerInitializationResultAsync(ServerInitializationResult.Failed, null, Token);
            await UntilAsync(() => studio.Prompts.Length == 1);
            studio.Get<EditorServer>().RequestRestart();
        }

        using GherkinLanguageServer server = studio.Create<GherkinLanguageServer>();
        Assert.IsNull(await server.CreateServerConnectionAsync(Token));
        await server.OnServerInitializationResultAsync(ServerInitializationResult.Failed, null, Token);
        Assert.HasCount(1, studio.Prompts);

        // The same values change nothing.
        studio.Observer!.OnNext(new SettingsUpdate(studio.ReadSettings(new[] { EditorOptions.EnabledSetting, EditorOptions.TrustedSetting }), default));
        Assert.IsTrue(server.Enabled);
        studio.Get<EditorServer>().RequestRestart();
        Assert.IsFalse(server.Enabled);
        studio.Settings[EditorOptions.EnabledSetting] = (SettingValueType.Boolean, "true");
        studio.Observer.OnNext(new SettingsUpdate(studio.ReadSettings(new[] { EditorOptions.EnabledSetting, EditorOptions.TrustedSetting }), default));
        Assert.IsTrue(server.Enabled);

        await server.OnServerInitializationResultAsync(ServerInitializationResult.Succeeded, null, Token);
        Assert.HasCount(1, studio.Prompts);
        await server.OnServerInitializationResultAsync(ServerInitializationResult.Failed, null, Token);
        await UntilAsync(() => studio.Prompts.Length == 2);
        Assert.AreEqual(Strings.EditorStopped, studio.Prompts[1]);
        Assert.IsFalse(server.Enabled);
    }

    /// <summary>Visual Studio only starts another server after it was told that the first one is off.</summary>
    [TestMethod]
    public async Task ARestartTurnsTheLanguageServerOffAndOn()
    {
        using GherkinLanguageServer server = studio.Create<GherkinLanguageServer>();
        await CallAsync("InitializeAsync", studio.Fake<ILanguageServerProviderClient>(), Token);
        await CallAsync("TryEnableProviderAsync", Token);

        studio.Get<EditorServer>().RequestRestart();
        await UntilAsync(() => States().Length >= 3);

        CollectionAssert.AreEqual(new[] { true, false, true }, States());

        Task CallAsync(string name, params object[] values) => (Task)typeof(GherkinLanguageServer)
            .GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, [.. values.Select(TypeOf)])!
            .Invoke(server, values)!;

        static Type TypeOf(object value) => value is CancellationToken ? typeof(CancellationToken) : typeof(ILanguageServerProviderClient);

        bool[] States() => [.. studio.Calls.Where(call => call.Name == "ILanguageServerProviderClient.SetEnabledStateAsync").Select(call => (bool)call.Arguments[0]!)];
    }

    [TestMethod]
    public async Task AfterAFailureTheUserCanLeaveTheLanguageServerOff()
    {
        using GherkinLanguageServer server = studio.Create<GherkinLanguageServer>();
        studio.Choices.Enqueue(Strings.CloseAction);
        studio.Get<EditorServer>().ReportFailure();
        await UntilAsync(() => studio.Prompts.Length == 1);
        await Task.Delay(50, Token);

        Assert.IsFalse(server.Enabled);
    }

    [TestMethod]
    public async Task AFailureOfTheLanguageServerOffersTheRestart()
    {
        using GherkinLanguageServer server = studio.Create<GherkinLanguageServer>();
        studio.Choices.Enqueue(Strings.RestartAction);
        studio.Get<EditorServer>().ReportFailure();
        await UntilAsync(() => studio.Prompts.Length == 1 && server.Enabled);

        // The settings are not available, so the server uses the values of a new installation. There is no server to start in a test.
        studio.Answers["IUnifiedSettingsService.SubscribeAsync"] = _ => throw new InvalidOperationException();
        studio.Answers["IUserPromptService.ShowUserPromptWithConfigurationAsync"] = _ => throw new InvalidOperationException();
        Assert.IsNull(await server.CreateServerConnectionAsync(Token));
        await UntilAsync(() => studio.Prompts.Length == 2);
        studio.Answers["IUnifiedSettingsService.SubscribeAsync"] = _ => throw new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => server.CreateServerConnectionAsync(Token));
    }

    private static UsageListResult Usages(bool isPartial, params DefinitionUsages[] definitions) => new() { IsPartial = isPartial, Definitions = definitions };

    private static DefinitionUsages Definition(string? text, int line, params CaseUsage[] cases) => DefinitionAt(text, line, 9, 33, cases);

    private static DefinitionUsages DefinitionAt(string? text, int line, int first, int end, params CaseUsage[] cases) => new()
    {
        Definition = new DefinitionInfo
        {
            Position = new SourcePosition(Steps, line, first), Text = text, Form = DefinitionForm.Sentence,
            Status = text is null ? DefinitionStatus.Unresolved : DefinitionStatus.Resolved, IsConditional = false,
        },
        End = new SourcePosition(Steps, line, end),
        ContextType = "C",
        Cases = cases,
    };

    private static CaseUsage Usage(string id, int line) => new()
    {
        FeaturePath = Feature,
        FeatureName = "Audit",
        CaseId = id,
        Title = "save",
        Line = line,
        Steps = [new StepUsage(new SourcePosition(Feature, line + 1, 7), "ready", false)],
    };

    private static CaseInfo Case(string id, int line) => new() { Id = id, Title = "save", Line = line, Tags = [id] };

    private static CaseListResult Cases(bool failed) => new()
    {
        IsPartial = false,
        Features =
        [
            new CaseFeature
            {
                Path = Feature,
                Name = "Audit",
                IsValid = true,
                Cases =
                [
                    new CaseItem(Case("A-1", 3), new CaseResult(CaseOutcome.Passed, 1)),
                    new CaseItem(Case("A-2", 9), new CaseResult(failed ? CaseOutcome.Failed : CaseOutcome.Passed, 1)),
                ],
            },
        ],
    };

    private static CodeElement Element(CodeElementKind kind, string name) => new() { Kind = kind, UniqueIdentifier = name, Description = name };

    private static CodeElementContext Place(ITextDocumentSnapshot document, int first, int last, params (string Key, string Value)[] properties)
    {
        int start = document.Lines[first - 1].Text.Start.Offset;
        return new CodeElementContext
        {
            Range = new TextRange(document, start, document.Lines[last - 1].Text.End.Offset - start),
            Properties = properties.ToDictionary(item => item.Key, item => item.Value),
        };
    }

    private Task ExecuteAsync<T>()
        where T : Command => studio.Create<T>().ExecuteCommandAsync(studio.Context(), Token);

    /// <summary>Asks for the tags as the editor does. Without a document, the editor asks for nothing.</summary>
    private async Task RequestTagsAsync(TextViewTagger<CodeLensTag> tagger, ITextDocumentSnapshot? document)
    {
        object connection = typeof(TextViewTagger<CodeLensTag>).GetProperty("TextViewTaggerInternal", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tagger)!;
        Type type = connection.GetType();
        if (document is null)
        {
            object nothing = Activator.CreateInstance(typeof(NormalizedTextRangeCollection), nonPublic: true)!;
            await (Task)tagger.GetType().GetMethod("RequestTagsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tagger, [nothing, false, Token])!;
            return;
        }

        type.GetProperty("DocumentUri")!.SetValue(connection, document.Uri);
        type.GetProperty("EditorHostService")!.SetValue(connection, studio.Fake<IEditorHostService>());
        type.GetMethod("Initialize")!.Invoke(connection, [studio.Fake(type.GetMethod("Initialize")!.GetParameters()[0].ParameterType)]);
        isRequesting = true;
        await (Task)type.GetMethod("RequestTagsAsync")!.Invoke(connection, [1, new[] { new OffsetRange(0, document.Length) }, false, Token])!;
        isRequesting = false;
    }

    private async Task<IEnumerable<TaggedTrackingTextRange<CodeLensTag>>> CreateTagsAsync(TextViewTagger<CodeLensTag> tagger, ITextDocumentSnapshot document) =>
        await (Task<IEnumerable<TaggedTrackingTextRange<CodeLensTag>>>)tagger.GetType().GetMethod("CreateTagsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(tagger, [document, Token])!;

    /// <summary>Waits for the answer with that number and returns its tags.</summary>
    private async Task<object[]> TagsAsync(int number)
    {
        await UntilAsync(() => tags.Count >= number);
        return tags.ElementAt(number - 1);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (!condition())
        {
            await Task.Delay(10, limit.Token);
        }
    }
}
