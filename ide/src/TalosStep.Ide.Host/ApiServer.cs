using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using StreamJsonRpc;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Settings;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Host.Creation;
using TalosStep.Ide.Host.Lsp;
using TalosStep.Ide.Host.Processes;
using TalosStep.Ide.Host.Running;

namespace TalosStep.Ide.Host;

/// <summary>Serves one client over a named pipe and ends with it or with the parent process.</summary>
internal sealed class ApiServer(Handshake handshake, IParentProcess parent, TimeSpan connectTimeout, TextWriter log)
{
    /// <summary>The lifecycle of an application can run commands after the test, so a stopped run gets time for them.</summary>
    private static readonly TimeSpan StopTime = TimeSpan.FromSeconds(30);

    public Task<int> RunAsync(string pipeName, CancellationToken cancellationToken) =>
        new PipeServer(parent, connectTimeout, log).RunAsync(pipeName, ServeAsync, cancellationToken);

    /// <summary>Answers until the client or its process ends. A run that is still open stops before this returns.</summary>
    private async Task<int> ServeAsync(Stream pipe, Task parentExit)
    {
        AnalysisWorkspace workspace = AnalysisWorkspace.CreateDefault();
        StepMatcher matcher = new();
        Navigator? reader = null;
        await using RunService runs = new(
            new CaseRunner(new RunProcessStarter(ProcessTable.Current), DotnetProgram.Current, StopTime),
            matcher,
            (project, token) => reader!.ReadProjectAsync(project, token),
            path => ProjectLocator.Find(path));
        using Navigator navigator = reader = new(workspace, matcher, runs, FolderWatcher.Start);
        SettingsEditor settings = new(navigator.ReadAsync, name => Environment.GetEnvironmentVariable(name));
        using JsonRpc rpc = new(new HeaderDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter()));
        rpc.AddLocalRpcTarget(new AnalysisApi(
            handshake,
            workspace,
            navigator,
            settings,
            new ProjectCreator(new ToolRunner(), DotnetProgram.Current, ProjectCreator.ShippedPackage),
            runs,
            new EvidenceService(navigator, settings, () => runs.History, matcher)));
        rpc.StartListening();
        await Task.WhenAny(rpc.Completion, parentExit).ConfigureAwait(false);
        return ExitCodes.Success;
    }
}
