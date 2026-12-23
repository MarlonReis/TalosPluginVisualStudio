using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StreamJsonRpc;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Recorder;
using TalosStep.Ide.Engine.Settings;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Host.Creation;
using TalosStep.Ide.Host.Running;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host;

/// <summary>The methods of the "api" mode. Every one needs a successful <c>initialize</c> first.</summary>
internal sealed class AnalysisApi(Handshake handshake, AnalysisWorkspace workspace, Navigator navigator, SettingsEditor settings, ProjectCreator creator, RunService runs, EvidenceService evidence) : ApiTarget
{
    private readonly TestInserter inserter = new(new FeatureAnalyzer());


    [JsonRpcMethod(ProtocolInfo.InitializeMethod)]
    public InitializeResult Initialize(InitializeRequest request)
    {
        InitializeResult result = Accept(handshake, request);
        workspace.SetTrust(request.TrustedFolders);
        runs.Open(request.SolutionFolder);
        return result;
    }

    [JsonRpcMethod(ProtocolInfo.ListFeaturesMethod)]
    public Task<FeatureListResult> ListFeaturesAsync(ProjectRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => workspace.ListFeaturesAsync(request.ProjectFile, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.AnalyzeFeatureMethod)]
    public Task<FeatureResult> AnalyzeFeatureAsync(FeatureRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => workspace.AnalyzeAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.ListBindingsMethod)]
    public Task<BindingListResult> ListBindingsAsync(ProjectRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => workspace.ListBindingsAsync(request.ProjectFile, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.MatchStepsMethod)]
    public Task<StepMatchResult> MatchStepsAsync(FeatureRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => workspace.MatchAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.ListUsagesMethod)]
    public Task<UsageListResult> ListUsagesAsync(FileRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => navigator.ListUsagesAsync(request.Path, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.ListResultsMethod)]
    public Task<ResultListResult> ListResultsAsync(FileRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => navigator.ListResultsAsync(request.Path, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.RenameSentenceMethod)]
    public Task<RenameSentenceResult> RenameSentenceAsync(RenameSentenceRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => navigator.RenameAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.ReadSettingsMethod)]
    public Task<SettingsResult> ReadSettingsAsync(ReadSettingsRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => settings.ReadAsync(request.Path, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.SaveSettingsMethod)]
    public Task<SaveSettingsResult> SaveSettingsAsync(SaveSettingsRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => settings.SaveAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.CreateProjectMethod)]
    public Task<NewProjectResult> CreateProjectAsync(NewProjectRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => creator.CreateAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.DiscardProjectMethod)]
    public Task<bool> DiscardProjectAsync(ProjectRequest request) => RunAsync(() => Task.FromResult(creator.Discard(request.ProjectFile)));

    [JsonRpcMethod(ProtocolInfo.ListCasesMethod)]
    public Task<CaseListResult> ListCasesAsync(ProjectRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => navigator.ListCasesAsync(request.ProjectFile, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.StartRunMethod)]
    public Task<RunInfo> StartRunAsync(RunRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => runs.Queue.StartAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.StopRunMethod)]
    public Task<bool> StopRunAsync(RunReference request) => RunAsync(() => Task.FromResult(runs.Queue.Stop(request.RunId)));

    [JsonRpcMethod(ProtocolInfo.RunChangesMethod)]
    public Task<RunChangesResult> WaitForRunsAsync(RunChangesRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => runs.Board.WaitAsync(request.After, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.ListMasksMethod)]
    public Task<MaskList> ListMasksAsync(FileRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => navigator.ListMasksAsync(request.Path, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.WriteTestMethod)]
    public Task<WriteTestResult> WriteTestAsync(WriteTestRequest request, CancellationToken cancellationToken) =>
        RunAsync(async () => TestWriter.Write(await navigator.ReadAsync(request.Path, cancellationToken).ConfigureAwait(false), request));

    [JsonRpcMethod(ProtocolInfo.InsertTestMethod)]
    public Task<EditResult> InsertTestAsync(InsertTestRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        EditsOf(inserter.Insert(await navigator.ReadAsync(request.Path, cancellationToken).ConfigureAwait(false), request, cancellationToken)));

    [JsonRpcMethod(ProtocolInfo.InsertCommandMethod)]
    public Task<EditResult> InsertCommandAsync(InsertCommandRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        EditsOf(CommandInserter.Insert(await navigator.ReadAsync(request.Path, cancellationToken).ConfigureAwait(false), request)));

    [JsonRpcMethod(ProtocolInfo.ReadEvidenceMethod)]
    public Task<EvidenceResult> ReadEvidenceAsync(EvidenceRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => evidence.ReadAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.CompareEvidenceMethod)]
    public Task<EvidenceComparison> CompareEvidenceAsync(EvidenceRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => evidence.CompareAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.ListEvidenceMethod)]
    public Task<EvidenceList> ListEvidenceAsync(ProjectRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => evidence.ListAsync(request.ProjectFile, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.DeleteEvidenceMethod)]
    public Task<DeleteEvidenceResult> DeleteEvidenceAsync(DeleteEvidenceRequest request, CancellationToken cancellationToken) =>
        RunAsync(() => evidence.DeleteAsync(request, cancellationToken));

    [JsonRpcMethod(ProtocolInfo.ListWindowsMethod)]
    public Task<WindowListResult> ListWindowsAsync(EmptyRequest request) =>
        RunAsync(() => Task.Run(() => new WindowListResult { Titles = WindowTitles.Read() }));

    [JsonRpcMethod(ProtocolInfo.ChangeDocumentsMethod)]
    public Task<bool> ChangeDocumentsAsync(ChangeDocumentsRequest request) => RunAsync(() =>
    {
        workspace.Change(request.Changes);
        return Task.FromResult(true);
    });

    [JsonRpcMethod(ProtocolInfo.CloseProjectMethod)]
    public Task<bool> CloseProjectAsync(ProjectRequest request) => RunAsync(() =>
    {
        workspace.Close(request.ProjectFile);
        return Task.FromResult(true);
    });

    private static EditResult EditsOf(InsertedCode code) => new(code.Refusal, [.. code.Files.Select(file => Navigator.EditsOf(file))]);
}
