using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StreamJsonRpc;
using TalosStep.Ide.Host;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Uses the real server and the JSON messages.</summary>
[TestClass]
public sealed class AnalysisApiTests
{
    private readonly TestFolder folder = new();
    private Task<int> server = null!;
    private JsonRpc client = null!;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public async Task InitializeAsync()
    {
        string name = TestPipe.NewName();
        server = new ApiServer(new Handshake("1.0.0", "10.0.0"), new EndlessParent(), TimeSpan.FromSeconds(20), TextWriter.Null)
            .RunAsync(name, TestContext.CancellationToken);
        NamedPipeClientStream pipe = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(TestContext.CancellationToken);
        client = new JsonRpc(new HeaderDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter()));
        client.StartListening();
    }

    [TestCleanup]
    public async Task CleanupAsync()
    {
        client.Dispose();
        await server;
        folder.Dispose();
    }

    [TestMethod]
    public async Task EveryMethodAnswers()
    {
        ProjectRequest project = new() { ProjectFile = folder.Write("P.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />") };
        string feature = folder.Write("a.feature", "Feature: F\nScenario: s\nGiven a");
        folder.Write("S.cs", "class S { object a = new TalosStep.Gherkin.Bindings<int>().Define(\"a\", (w, s) => { }); }");
        await SendAsync<InitializeResult>(ProtocolInfo.InitializeMethod, new InitializeRequest
        {
            ProtocolVersion = ProtocolInfo.Version,
            SolutionFolder = folder.Root,
        });

        FeatureListResult features = await SendAsync<FeatureListResult>(ProtocolInfo.ListFeaturesMethod, project);
        BindingListResult bindings = await SendAsync<BindingListResult>(ProtocolInfo.ListBindingsMethod, project);
        CaseListResult cases = await SendAsync<CaseListResult>(ProtocolInfo.ListCasesMethod, project);
        string caseId = cases.Features.Single().Cases.Single().Case.Id;
        RunInfo run = await SendAsync<RunInfo>(ProtocolInfo.StartRunMethod, new RunRequest { ProjectFile = project.ProjectFile, CaseIds = [caseId] });

        // This project does not reference TalosStep, so a file alone does not lead to it.
        await Assert.ThrowsAsync<RemoteInvocationException>(() => SendAsync<RunInfo>(ProtocolInfo.StartRunMethod, new RunRequest { FeaturePath = feature }));
        bool stopped = await SendAsync<bool>(ProtocolInfo.StopRunMethod, new RunReference { RunId = run.Id });
        RunInfo last = run;
        for (long number = 0; last.State != RunState.Finished;)
        {
            RunChangesResult changes = await SendAsync<RunChangesResult>(ProtocolInfo.RunChangesMethod, new RunChangesRequest { After = number });
            number = changes.Number;
            last = changes.Runs.LastOrDefault() ?? last;
        }

        Assert.IsTrue(stopped);
        Assert.AreEqual(RunOutcome.Cancelled, last.Outcome);
        bool changed = await SendAsync<bool>(ProtocolInfo.ChangeDocumentsMethod, new ChangeDocumentsRequest
        {
            Changes = [new DocumentChange { Path = feature, Version = 1, Text = "Feature: G\nScenario: s\nGiven: a" }],
        });
        FeatureRequest request = new() { ProjectFile = project.ProjectFile, Path = feature };
        FeatureResult analyzed = await SendAsync<FeatureResult>(ProtocolInfo.AnalyzeFeatureMethod, request);
        StepMatchResult steps = await SendAsync<StepMatchResult>(
            ProtocolInfo.MatchStepsMethod,
            new FeatureRequest { ProjectFile = project.ProjectFile, Path = feature, Version = 2, Text = "Feature: F\nScenario: s\nGiven a" });
        UsageListResult usages = await SendAsync<UsageListResult>(ProtocolInfo.ListUsagesMethod, new FileRequest { Path = folder.PathOf("S.cs") });
        ResultListResult results = await SendAsync<ResultListResult>(ProtocolInfo.ListResultsMethod, new FileRequest { Path = feature });
        RenameSentenceResult rename = await SendAsync<RenameSentenceResult>(ProtocolInfo.RenameSentenceMethod, new RenameSentenceRequest
        {
            Definition = new SourcePosition(folder.PathOf("S.cs"), 1, 1), OldText = "a", NewText = "b",
        });
        string settingsFile = folder.PathOf("talosstep.json");
        SaveSettingsResult saved = await SendAsync<SaveSettingsResult>(
            ProtocolInfo.SaveSettingsMethod, new SaveSettingsRequest { Path = settingsFile, Changes = [new SettingChange("pollMs", "5")] });
        SettingsResult settings = await SendAsync<SettingsResult>(ProtocolInfo.ReadSettingsMethod, new ReadSettingsRequest { Path = settingsFile });
        NewProjectResult created = await SendAsync<NewProjectResult>(
            ProtocolInfo.CreateProjectMethod, new NewProjectRequest { Name = "1", Folder = folder.Root, Application = "", WindowTitle = "t" });
        bool discarded = await SendAsync<bool>(ProtocolInfo.DiscardProjectMethod, project);
        MaskList masks = await SendAsync<MaskList>(ProtocolInfo.ListMasksMethod, new FileRequest { Path = feature });
        RecordedStep step = new() { Command = TestCommand.Click, Selector = "Save" };
        WriteTestResult test = await SendAsync<WriteTestResult>(ProtocolInfo.WriteTestMethod, new WriteTestRequest
        {
            Path = folder.PathOf("S.cs"), Style = TestStyle.Fluent, CaseId = "A-1", Title = "t", Window = "w", Steps = [step],
        });
        EditResult inserted = await SendAsync<EditResult>(
            ProtocolInfo.InsertTestMethod, new InsertTestRequest(folder.PathOf("S.cs"), 1, TestStyle.Fluent, "void M() { }", ""));
        EditResult command = await SendAsync<EditResult>(ProtocolInfo.InsertCommandMethod, new InsertCommandRequest(folder.PathOf("S.cs"), 1, 1, step));
        folder.Write("T/T.csproj", "<Project><ItemGroup><PackageReference Include=\"TalosStep\" /></ItemGroup></Project>");
        EditResult method = await SendAsync<EditResult>(
            ProtocolInfo.InsertTestMethod, new InsertTestRequest(folder.Write("T/T.cs", "class T { }"), 1, TestStyle.Fluent, "void M() { }", ""));
        WindowListResult windows = await SendAsync<WindowListResult>(ProtocolInfo.ListWindowsMethod, new EmptyRequest());
        EvidenceRequest evidence = new(EvidenceFolder.Write(folder.PathOf("other"), "r", caseId, Core.Outcome.Failed, []), caseId, project.ProjectFile);
        EvidenceResult attempt = await SendAsync<EvidenceResult>(ProtocolInfo.ReadEvidenceMethod, evidence);
        EvidenceComparison comparison = await SendAsync<EvidenceComparison>(ProtocolInfo.CompareEvidenceMethod, evidence);
        EvidenceList list = await SendAsync<EvidenceList>(ProtocolInfo.ListEvidenceMethod, project);
        DeleteEvidenceResult deleted = await SendAsync<DeleteEvidenceResult>(
            ProtocolInfo.DeleteEvidenceMethod, new DeleteEvidenceRequest(project.ProjectFile, [folder.Root]));
        bool closed = await SendAsync<bool>(ProtocolInfo.CloseProjectMethod, project);

        Assert.AreEqual("F", features.Features.Single().Name);
        Assert.AreEqual((0, 0, RenameRefusal.NotFound), (usages.Definitions.Count, results.Cases.Count, rename.Refusal));
        Assert.AreEqual(DefinitionForm.Sentence, bindings.Targets.Single().Registries.Single().Definitions.Single().Form);
        Assert.AreEqual(DiagnosticCode.Syntax, analyzed.Diagnostics.Single().Code);
        Assert.AreEqual(3, analyzed.Diagnostics.Single().Position.Line);
        Assert.AreEqual(StepStatus.Matched, steps.Steps.Single().Status);
        Assert.AreEqual(1, steps.Steps.Single().Definitions.Single().Line);
        Assert.IsTrue(changed && closed);
        Assert.AreEqual(SaveStatus.Saved, saved.Status);
        Assert.AreEqual(SettingOrigin.File, settings.Settings.Single(setting => setting.Name == "pollMs").Origin);
        Assert.HasCount(2, created.Problems);
        Assert.IsFalse(discarded);
        Assert.IsNotNull(windows.Titles);
        Assert.AreEqual((EvidenceStatus.Valid, EvidenceStatus.Missing, 0), (attempt.Status, comparison.PassedStatus, list.Items.Count));
        Assert.AreEqual(new DeleteEvidenceResult(0, 1), deleted);

        Assert.AreEqual(new TextEditInfo(1, 10, 1, 10, "\n    void M() { }\n"), method.Files.Single().Edits.Single());

        // A file of no TalosStep project has no known masks and no place for code.
        Assert.IsFalse(masks.IsCertain);
        Assert.AreEqual((EditRefusal.NoProject, EditRefusal.NoProject, EditRefusal.NoProject), (test.Refusal, inserted.Refusal, command.Refusal));
    }

    [TestMethod]
    public async Task RequestBeforeInitializeIsRefused()
    {
        RemoteInvocationException exception = await Assert.ThrowsAsync<RemoteInvocationException>(
            () => SendAsync<FeatureListResult>(ProtocolInfo.ListFeaturesMethod, new ProjectRequest { ProjectFile = "x" }));

        Assert.AreEqual(ProtocolErrorCodes.NotInitialized, exception.ErrorCode);
    }

    [TestMethod]
    public async Task EngineErrorsKeepTheirCode()
    {
        await SendAsync<InitializeResult>(ProtocolInfo.InitializeMethod, new InitializeRequest
        {
            ProtocolVersion = ProtocolInfo.Version,
            SolutionFolder = folder.Root,
            TrustedFolders = folder.Root,
        });

        RemoteInvocationException exception = await Assert.ThrowsAsync<RemoteInvocationException>(
            () => SendAsync<bool>(ProtocolInfo.CloseProjectMethod, new ProjectRequest { ProjectFile = "x" }));

        Assert.AreEqual(ProtocolErrorCodes.InvalidProject, exception.ErrorCode);
    }

    private Task<T> SendAsync<T>(string method, object request) =>
        client.InvokeWithCancellationAsync<T>(method, [request], TestContext.CancellationToken);

    private sealed class EndlessParent : IParentProcess
    {
        public Task WaitForExitAsync(CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);
    }
}
