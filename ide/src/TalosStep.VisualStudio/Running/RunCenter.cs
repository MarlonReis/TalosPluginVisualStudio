using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Running;

/// <summary>A message that the user can turn off.</summary>
internal enum RunNotice
{
    /// <summary>The tests use the only mouse and keyboard.</summary>
    Desktop,

    /// <summary>A breakpoint in a definition stops before the window opens.</summary>
    Breakpoints,
}

/// <summary>Shows the output of the build and of the tests.</summary>
internal interface IRunOutput
{
    void WriteLine(string line);
}

/// <summary>The parts of Visual Studio that a run uses. A test replaces them.</summary>
internal interface IRunSupport
{
    /// <summary>True when the user still wants the message.</summary>
    Task<bool> IsWantedAsync(RunNotice notice, CancellationToken cancellationToken);

    Task TurnOffAsync(RunNotice notice, CancellationToken cancellationToken);

    /// <summary>True when the user keeps the recordings of the runs that pass.</summary>
    Task<bool> KeepsVideosAsync(CancellationToken cancellationToken);

    /// <summary>Turns that option on.</summary>
    Task KeepVideosAsync(CancellationToken cancellationToken);

    /// <summary>Saves the open files, because the build reads the disk, and creates the output channel and shows the panel of the run.</summary>
    Task PrepareAsync(CancellationToken cancellationToken);

    /// <summary>Attaches the managed debugger if the process is still the same one.</summary>
    Task<bool> AttachAsync(DebugTarget target, CancellationToken cancellationToken);
}

/// <summary>
/// Starts and follows the runs of the whole extension. The panel, the menus, the lenses and the margin all use it. It asks the helper
/// process for news only while a run is open.
/// </summary>
internal sealed class RunCenter(HostService host, IShell shell, IRunSupport support, IRunOutput output, IExtensionLog log)
{
    private readonly object gate = new();
    private readonly Dictionary<string, RunInfo> open = new(StringComparer.Ordinal);
    private readonly HashSet<string> finished = new(StringComparer.Ordinal);
    private bool isWatching;

    /// <summary>Raised after the state of a run changed. The argument is the new state.</summary>
    public event Action<RunInfo>? Changed;

    /// <summary>Raised after the steps of a case changed.</summary>
    public event Action<LiveCase>? LiveChanged;

    /// <summary>The runs that did not finish, in the order of the queue.</summary>
    public IReadOnlyList<RunInfo> Open
    {
        get
        {
            lock (gate)
            {
                return [.. open.Values.OrderBy(run => run.Id, StringComparer.Ordinal)];
            }
        }
    }

    /// <summary>What an open run is doing with a case, or null.</summary>
    public RunState? StateOf(string caseId)
    {
        RunState? state = null;
        foreach (RunInfo run in Open.Where(run => run.CaseIds.Contains(caseId, StringComparer.OrdinalIgnoreCase)))
        {
            // A case can run now and wait again in the queue.
            state = state is null or RunState.Queued ? run.State : state;
        }

        return state;
    }

    /// <summary>Asks what the user must know and puts the run in the queue.</summary>
    public Task StartAsync(RunRequest request, CancellationToken cancellationToken) => StartAsync([request], cancellationToken);

    /// <inheritdoc cref="StartAsync(RunRequest, CancellationToken)"/>
    public async Task StartAsync(IReadOnlyList<RunRequest> requests, CancellationToken cancellationToken)
    {
        if (!await ConfirmAsync(RunNotice.Desktop, Strings.RunWarning, Strings.RunAction, cancellationToken).ConfigureAwait(false)
            || (requests.Any(request => request.IsDebug) && !await ConfirmAsync(RunNotice.Breakpoints, Strings.DebugExplanation, Strings.DebugAction, cancellationToken).ConfigureAwait(false)))
        {
            return;
        }

        await support.PrepareAsync(cancellationToken).ConfigureAwait(false);
        bool keepsVideo = await support.KeepsVideosAsync(cancellationToken).ConfigureAwait(false);
        foreach (RunRequest request in requests)
        {
            await SendAsync(request with { KeepsVideo = keepsVideo }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Stops the run and the ones in the queue. Each one still ends with its own result.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // The last one first, so that the queue does not start a run that is about to stop.
        foreach (RunInfo run in Open.Reverse())
        {
            await StopAsync(run, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendAsync(RunRequest request, CancellationToken cancellationToken)
    {
        RunInfo run;
        try
        {
            run = await host.InvokeAsync<RunInfo>(ProtocolInfo.StartRunMethod, request, cancellationToken).ConfigureAwait(false);
        }
        catch (HostUnavailableException exception) when (
            exception.ErrorCode is ProtocolErrorCodes.InvalidCase or ProtocolErrorCodes.InvalidDocument or ProtocolErrorCodes.InvalidProject)
        {
            await shell.TellAsync(Strings.RunNoCases, cancellationToken).ConfigureAwait(false);
            return;
        }

        Update(run);
        lock (gate)
        {
            if (!isWatching)
            {
                isWatching = true;
                _ = WatchAsync();
            }
        }

        await WarnAsync(Strings.DebugFixedLimits, run.FixedLimits, cancellationToken).ConfigureAwait(false);
        await WarnAsync(Strings.RunFixedVideo, run.FixedVideo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The code of the project wins over an option of the IDE, so the user must know where.</summary>
    private Task WarnAsync(string message, IReadOnlyList<SourcePosition> places, CancellationToken cancellationToken) => places.Count == 0
        ? Task.CompletedTask
        : shell.TellAsync(
            UsageText.Format(message, string.Join(Environment.NewLine, places.Select(place =>
                $"{Path.GetFileName(place.Path)}:{place.Line.ToString(CultureInfo.InvariantCulture)}"))),
            cancellationToken);

    private Task StopAsync(RunInfo run, CancellationToken cancellationToken) =>
        host.InvokeAsync<bool>(ProtocolInfo.StopRunMethod, new RunReference { RunId = run.Id }, cancellationToken);

    private async Task<bool> ConfirmAsync(RunNotice notice, string message, string action, CancellationToken cancellationToken)
    {
        if (!await support.IsWantedAsync(notice, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        string? answer = await shell.ChooseAsync(message, [action, Strings.DoNotShowAgain, Strings.CancelAction], cancellationToken).ConfigureAwait(false);
        if (answer == Strings.DoNotShowAgain)
        {
            await support.TurnOffAsync(notice, cancellationToken).ConfigureAwait(false);
        }

        return answer is not null && answer != Strings.CancelAction;
    }

    private void Update(RunInfo run)
    {
        lock (gate)
        {
            // The answer to the start can arrive after the first news.
            if (finished.Contains(run.Id) || (run.State == RunState.Queued && open.ContainsKey(run.Id)))
            {
                return;
            }

            if (run.State == RunState.Finished)
            {
                open.Remove(run.Id);
                finished.Add(run.Id);
            }
            else
            {
                open[run.Id] = run;
            }
        }

        Changed?.Invoke(run);
    }

    private async Task WatchAsync()
    {
        long number = 0;
        try
        {
            while (true)
            {
                RunChangesResult news = await host.InvokeAsync<RunChangesResult>(
                    ProtocolInfo.RunChangesMethod, new RunChangesRequest { After = number }, CancellationToken.None).ConfigureAwait(false);
                number = news.Number;
                foreach (string line in news.Output)
                {
                    output.WriteLine(line);
                }

                foreach (LiveCase item in news.Live)
                {
                    LiveChanged?.Invoke(item);
                }

                foreach (RunInfo run in news.Runs)
                {
                    await ReceiveAsync(run).ConfigureAwait(false);
                }

                Lose(run => !news.OpenRuns.Contains(run.Id));
                lock (gate)
                {
                    if (open.Count == 0)
                    {
                        isWatching = false;
                        return;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            // Last barrier of a background task. The type is enough for the log.
            log.Write($"The run cannot be followed: {exception.GetType().Name}.");
            lock (gate)
            {
                isWatching = false;
            }

            bool hadRuns = Open.Count > 0;
            Lose(_ => true);
            if (hadRuns)
            {
                await shell.ReportAsync(exception, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private async Task ReceiveAsync(RunInfo run)
    {
        bool isOpen = Open.Any(item => item.Id == run.Id);
        Update(run);
        if (run.State == RunState.WaitingForDebugger)
        {
            _ = AttachAsync(run);
        }
        else if (run.State == RunState.Finished && isOpen && Explain(run) is { } message)
        {
            await shell.TellAsync(message, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task AttachAsync(RunInfo run)
    {
        try
        {
            if (await support.AttachAsync(run.Debugger!, CancellationToken.None).ConfigureAwait(false))
            {
                Update(run with { State = RunState.Running, Debugger = null });
                return;
            }
        }
        catch (Exception exception)
        {
            log.Write($"The debugger did not attach: {exception.GetType().Name}.");
        }

        try
        {
            // Nobody else would end a process that waits for a debugger.
            await StopAsync(run, CancellationToken.None).ConfigureAwait(false);
            await shell.TellAsync(Strings.DebugFailed, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            log.Write($"The run was not stopped: {exception.GetType().Name}.");
        }
    }

    /// <summary>What the user must know about the end of a run and does not see in the results.</summary>
    private static string? Explain(RunInfo run)
    {
        string? message = run.Outcome switch
        {
            RunOutcome.BuildFailed => Strings.RunBuildFailed,
            RunOutcome.NoTests => Strings.RunNoTests,
            RunOutcome.Incomplete => Strings.RunIncomplete,
            RunOutcome.Unsupported => Strings.RunUnsupported,
            _ => null,
        };
        string? left = run.LeftProcesses.Count > 0
            ? UsageText.Format(Strings.RunLeftProcesses, string.Join(Environment.NewLine, run.LeftProcesses))
            : null;
        return message is null ? left : left is null ? message : message + Environment.NewLine + left;
    }

    /// <summary>Ends the runs of a helper process that is gone. Its cases have no result, so they never look passed.</summary>
    private void Lose(Func<RunInfo, bool> isLost)
    {
        foreach (RunInfo run in Open.Where(isLost))
        {
            Update(run with { State = RunState.Finished, Outcome = RunOutcome.Incomplete, Debugger = null });
        }
    }
}
