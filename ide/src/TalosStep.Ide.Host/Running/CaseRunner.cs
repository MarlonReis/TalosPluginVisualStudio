using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Running;
using TalosStep.Ide.Engine.Settings;
using TalosStep.Ide.Host.Processes;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Running;

/// <summary>One run to do. The cases were already found in the project.</summary>
/// <param name="ProjectFile">Absolute path of the project.</param>
/// <param name="CaseIds">At least one case.</param>
/// <param name="IsDebug">True to wait for a debugger.</param>
/// <param name="Folder">The own folder of this run.</param>
internal sealed record RunOrder(string ProjectFile, ImmutableArray<string> CaseIds, bool IsDebug, string Folder)
{
    /// <summary>The pipe that receives the events of the framework, or null.</summary>
    public string? EventPipe { get; init; }

    /// <summary>True to keep the recording of a case that passes.</summary>
    public bool KeepsVideo { get; init; }
}

/// <summary>How a run ended.</summary>
internal sealed record RunReport(
    RunOutcome Outcome, DateTime StartedUtc, ImmutableArray<CaseRun> Cases, ImmutableArray<string> LeftProcesses);

/// <summary>Receives the progress of a run.</summary>
internal interface IRunObserver
{
    void OnState(RunState state, DebugTarget? debugger = null);

    void OnOutput(string line);
}

/// <summary>Compiles a project and runs some of its cases.</summary>
internal interface ICaseRunner
{
    /// <param name="order">What to run.</param>
    /// <param name="observer">Receives the progress.</param>
    /// <param name="stop">Asks for a normal end. The task still ends with a report.</param>
    Task<RunReport> RunAsync(RunOrder order, IRunObserver observer, CancellationToken stop);
}

/// <summary>Uses the <c>dotnet</c> command for everything, so the tests run in their own process.</summary>
/// <param name="starter">Starts the command.</param>
/// <param name="dotnet">Absolute path of the command.</param>
/// <param name="stopTime">How long a stopped run can clean up before its processes are ended.</param>
/// <param name="longestCommand">The limit of the system, or null for <see cref="CaseFilter.LongestCommand"/>.</param>
internal sealed class CaseRunner(IRunProcessStarter starter, string dotnet, TimeSpan stopTime, int? longestCommand = null)
    : ICaseRunner
{
    /// <summary>The lifecycle of an application can run commands after the test, so a stopped run gets time for them.</summary>
    private static readonly TimeSpan _usualStopTime = TimeSpan.FromSeconds(30);

    /// <summary>Runs the real command.</summary>
    public static CaseRunner CreateDefault() => new(new RunProcessStarter(ProcessTable.Current), DotnetProgram.Current, _usualStopTime);

    /// <summary>Tells when a run was stopped.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The exit code of Microsoft.Testing.Platform when no test matches the filter.</summary>
    internal const int NoTestsExitCode = 8;

    /// <summary>The exit code of Microsoft.Testing.Platform for an option that it does not know.</summary>
    internal const int InvalidOptionExitCode = 5;

    private static readonly string[] _options = ["--filter", "--report-trx", "--results-directory"];
    private static readonly IReadOnlyDictionary<string, string> _noVariables = ImmutableDictionary<string, string>.Empty;
    private static readonly Regex _waiting = new(@"Process Id: (\d{1,9}), Name: ", RegexOptions.CultureInvariant);

    private static readonly ImmutableDictionary<string, string> _debugVariables =
        DebugLimits.Variables.ToImmutableDictionary().Add("TESTINGPLATFORM_WAIT_ATTACH_DEBUGGER", "1");

    private readonly HashSet<string> checkedProjects = new(StringComparer.OrdinalIgnoreCase);

    private IRunProcessStarter Starter { get; } = starter;

    private string Program { get; } = dotnet;

    private TimeSpan StopTime { get; } = stopTime;

    private int LongestCommand { get; } = longestCommand ?? CaseFilter.LongestCommand;

    public Task<RunReport> RunAsync(RunOrder order, IRunObserver observer, CancellationToken stop) =>
        new Session(this, order, observer, stop).RunAsync();

    private sealed class Session(CaseRunner owner, RunOrder order, IRunObserver observer, CancellationToken stop)
    {
        private readonly List<string> left = [];
        private IRunProcess? current;
        private DateTime stopped = DateTime.MaxValue;
        private readonly string folder = Path.GetDirectoryName(order.ProjectFile)!;

        public async Task<RunReport> RunAsync()
        {
            DateTime started = owner.Clock.GetUtcNow().UtcDateTime;
            observer.OnState(RunState.Building);

            // Without shared servers, a stopped build leaves no process and never ends one that another program uses.
            int? build = await ExecuteAsync(
                ["build", order.ProjectFile, "--nologo", "-nodeReuse:false", "-p:UseSharedCompilation=false"], _noVariables, observer.OnOutput);
            if (stop.IsCancellationRequested || build != 0)
            {
                return All(started, stop.IsCancellationRequested ? RunOutcome.Cancelled : RunOutcome.BuildFailed);
            }

            if (!await HasOptionsAsync())
            {
                return All(started, stop.IsCancellationRequested ? RunOutcome.Cancelled : RunOutcome.Unsupported);
            }

            started = owner.Clock.GetUtcNow().UtcDateTime;
            observer.OnState(RunState.Running);
            ImmutableDictionary<string, string> variables = order.IsDebug ? _debugVariables : ImmutableDictionary<string, string>.Empty;
            if (order.EventPipe is { } pipe)
            {
                variables = variables.Add("TALOSSTEP_EVENTS_PIPE", pipe);
            }

            if (order.KeepsVideo)
            {
                variables = variables.SetItem(KeptVideo.Variable.Key, KeptVideo.Variable.Value);
            }

            List<CaseRun> cases = [];
            string[] start = ["run", "--project", order.ProjectFile, "--no-build", "--"];
            int used = CaseFilter.LengthOf(owner.Program) + start.Concat(Options("--filter", string.Empty, 999)).Sum(CaseFilter.LengthOf);
            int number = 0;
            foreach ((string filter, ImmutableArray<string> ids) in CaseFilter.Split(order.CaseIds, used, owner.LongestCommand))
            {
                number++;
                if (stop.IsCancellationRequested)
                {
                    cases.AddRange(ids.Select(id => new CaseRun(id, CaseOutcome.Cancelled, 0)));
                    continue;
                }

                int? exit = await ExecuteAsync(
                    [.. start, .. Options("--filter", filter, number)], variables, Watch);
                if (exit == InvalidOptionExitCode)
                {
                    lock (owner.checkedProjects)
                    {
                        owner.checkedProjects.Remove(order.ProjectFile);
                    }
                }

                cases.AddRange(Read(ids, FolderOf(number), exit));
            }

            return new RunReport(Summarize(cases), started, [.. cases], [.. left]);
        }

        private string FolderOf(int number) => Path.Combine(order.Folder, number.ToString(CultureInfo.InvariantCulture));

        private string[] Options(string option, string filter, int number) =>
            [option, filter, "--report-trx", "--results-directory", FolderOf(number)];

        private RunReport All(DateTime started, RunOutcome outcome)
        {
            CaseOutcome result = outcome switch
            {
                RunOutcome.Cancelled => CaseOutcome.Cancelled,
                RunOutcome.BuildFailed => CaseOutcome.BuildFailed,
                _ => CaseOutcome.Unknown,
            };
            return new RunReport(outcome, started, [.. order.CaseIds.Select(id => new CaseRun(id, result, 0))], [.. left]);
        }

        /// <summary>Asks the test program for its options once for each project.</summary>
        private async Task<bool> HasOptionsAsync()
        {
            lock (owner.checkedProjects)
            {
                if (owner.checkedProjects.Contains(order.ProjectFile))
                {
                    return true;
                }
            }

            List<string> help = [];
            await ExecuteAsync(["run", "--project", order.ProjectFile, "--no-build", "--", "--help"], _noVariables, help.Add);
            string[] words = [.. help.SelectMany(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))];
            bool hasAll = _options.All(option => words.Contains(option, StringComparer.Ordinal));
            if (hasAll)
            {
                lock (owner.checkedProjects)
                {
                    owner.checkedProjects.Add(order.ProjectFile);
                }
            }
            else
            {
                help.ForEach(observer.OnOutput);
            }

            return hasAll;
        }

        /// <summary>Runs one command. A stop asks for a normal end first and ends the processes only after the limit.</summary>
        /// <returns>The exit code, or null when the command did not start or did not end by itself.</returns>
        private async Task<int?> ExecuteAsync(
            string[] arguments, IReadOnlyDictionary<string, string> variables, Action<string> write)
        {
            using IRunProcess? process = owner.Starter.Start(new ToolCommand(owner.Program, arguments, folder), variables, write);
            current = process;
            if (process is null)
            {
                return null;
            }

            try
            {
                return await process.Exit.WaitAsync(stop);
            }
            catch (OperationCanceledException)
            {
                stopped = owner.Clock.GetUtcNow().UtcDateTime;
                observer.OnState(RunState.Stopping);
                process.Interrupt();
                await Task.WhenAny(process.Exit, Task.Delay(owner.StopTime, CancellationToken.None));

                // The program can end and leave a process behind, so the tree is checked in both cases.
                left.AddRange(process.End().Select(item => item.ToString()));
                return null;
            }
        }

        /// <summary>Finds the line of the test program that says which process waits for a debugger.</summary>
        private void Watch(string line)
        {
            observer.OnOutput(line);
            Match match = _waiting.Match(line);
            if (!order.IsDebug || !match.Success)
            {
                return;
            }

            int id = int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture);

            // The line is only text. The process must also be one that this run started.
            if (current!.FindChild(id) is { } child)
            {
                observer.OnState(RunState.WaitingForDebugger, new DebugTarget(child.Id, child.StartedUtc, child.Name));
            }
        }

        private IEnumerable<CaseRun> Read(ImmutableArray<string> ids, string results, int? exit)
        {
            ImmutableArray<TrxResult>? found = TrxReader.ReadFolder(results);
            CaseOutcome missing = stop.IsCancellationRequested ? CaseOutcome.Cancelled
                : exit == NoTestsExitCode || found is not null ? CaseOutcome.NotFound
                : CaseOutcome.Unknown;
            foreach (string id in ids)
            {
                // A failure after the stop comes from the stop. The worst result wins when the project has two tests with one ID.
                TrxResult? result = (found ?? []).Where(item => item.Categories.Contains(id, StringComparer.OrdinalIgnoreCase))
                    .MaxBy(item => item.Outcome switch { CaseOutcome.Passed => 0, CaseOutcome.Skipped => 1, _ => 2 });
                CaseOutcome outcome = result is null ? missing
                    : result.EndUtc > stopped && result.Outcome != CaseOutcome.Passed ? CaseOutcome.Cancelled
                    : result.Outcome;
                yield return new CaseRun(id, outcome, result?.DurationMs ?? 0) { EvidenceFolder = result?.EvidenceFolder };
            }
        }

        private static RunOutcome Summarize(List<CaseRun> cases)
        {
            HashSet<CaseOutcome> found = [.. cases.Select(item => item.Outcome)];
            return found.Contains(CaseOutcome.Cancelled) ? RunOutcome.Cancelled
                : found.Contains(CaseOutcome.Failed) ? RunOutcome.Failed
                : found.Contains(CaseOutcome.Unknown) ? RunOutcome.Incomplete
                : found.Contains(CaseOutcome.NotFound) ? RunOutcome.NoTests
                : found.Contains(CaseOutcome.Skipped) ? RunOutcome.Skipped
                : RunOutcome.Passed;
        }
    }
}
