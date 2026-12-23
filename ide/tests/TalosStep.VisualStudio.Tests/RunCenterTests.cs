using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.InProc;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;

namespace TalosStep.VisualStudio.Tests;

/// <summary>Follows runs with a helper process that says what each test needs.</summary>
[TestClass]
public sealed class RunCenterTests
{
    private readonly CultureInfo language = CultureInfo.CurrentUICulture;
    private readonly FakeShell shell = new();
    private readonly ScriptedHost host = new();
    private readonly FakeLog log = new();
    private readonly Support support = new();
    private readonly Channel<RunChangesResult> news = Channel.CreateUnbounded<RunChangesResult>();
    private readonly ConcurrentQueue<RunInfo> changes = new();
    private RunCenter center = null!;
    private int runs;

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestInitialize]
    public void Create()
    {
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        host.Answer = async (method, request, token) => method switch
        {
            ProtocolInfo.StartRunMethod => Run("r" + ++runs, RunState.Queued) with { IsDebug = ((RunRequest)request).IsDebug },
            ProtocolInfo.RunChangesMethod => await news.Reader.ReadAsync(token),
            _ => true,
        };
        HostService service = new(host, new FakeSolutions(new SolutionInfo(Path.Combine(Path.GetTempPath(), "App.sln"), [])));
        center = new RunCenter(service, shell, support, support, log);
        center.Changed += changes.Enqueue;
    }

    [TestCleanup]
    public void Restore() => CultureInfo.CurrentUICulture = language;

    [TestMethod]
    public async Task ARunIsFollowedUntilItEnds()
    {
        await center.StartAsync(new RunRequest { CaseIds = ["A-1"] }, Token);
        Assert.AreEqual(RunState.Queued, center.StateOf("a-1"));
        Send(["building"], Run("r1", RunState.Building));
        await StateAsync(RunState.Building);
        Send([], Run("r1", RunState.Finished) with { Outcome = RunOutcome.Passed });
        await StateAsync(RunState.Finished);

        Assert.IsNull(center.StateOf("A-1"));
        Assert.IsEmpty(center.Open);
        Assert.AreEqual("building", support.Lines.Single());
        Assert.IsEmpty(shell.Told);
        Assert.IsTrue(support.IsPrepared);
        Assert.AreEqual(2, host.Requests.Count(item => item.Method == ProtocolInfo.RunChangesMethod));

        // The next run is followed again.
        await center.StartAsync(new RunRequest { CaseIds = ["A-1"] }, Token);
        Send([], Run("r2", RunState.Finished));
        await UntilAsync(() => center.Open.Count == 0);
    }

    [TestMethod]
    [DataRow(0, true, 0)]
    [DataRow(1, true, 1)]
    [DataRow(2, false, 0)]
    [DataRow(9, false, 0)]
    public async Task TheUserDecidesAfterTheWarning(int choice, bool starts, int turnedOff)
    {
        shell.Choice = choice;

        await center.StartAsync(new RunRequest(), Token);

        Assert.AreEqual(starts, host.Requests.Any(item => item.Method == ProtocolInfo.StartRunMethod));
        Assert.AreEqual(turnedOff, support.TurnedOff.Count);
        Assert.AreEqual(Strings.RunWarning, shell.Asked.Single());
        Send([], Run("r1", RunState.Finished));
    }

    [TestMethod]
    public async Task MessagesThatAreOffDoNotAppear()
    {
        support.Wanted = false;

        await center.StartAsync([new RunRequest { IsDebug = true }, new RunRequest()], Token);

        Assert.IsEmpty(shell.Asked);
        Assert.AreEqual(2, center.Open.Count);
        await center.StopAsync(Token);
        CollectionAssert.AreEqual(
            new[] { "r2", "r1" }, host.Requests.Select(item => item.Request).OfType<RunReference>().Select(item => item.RunId).ToArray());
    }

    [TestMethod]
    [DataRow(RunOutcome.BuildFailed, nameof(Strings.RunBuildFailed))]
    [DataRow(RunOutcome.NoTests, nameof(Strings.RunNoTests))]
    [DataRow(RunOutcome.Incomplete, nameof(Strings.RunIncomplete))]
    [DataRow(RunOutcome.Unsupported, nameof(Strings.RunUnsupported))]
    public async Task TheUserReadsWhyThereIsNoResult(RunOutcome outcome, string text)
    {
        await center.StartAsync(new RunRequest(), Token);
        Send([], Run("r1", RunState.Finished) with { Outcome = outcome, LeftProcesses = ["Payroll (7)"] });
        await UntilAsync(() => shell.Told.Count > 0);

        StringAssert.StartsWith(shell.Told.Single(), Strings.Get(text));
        StringAssert.EndsWith(shell.Told.Single(), "Payroll (7)");
        await center.StartAsync(new RunRequest(), Token);
        Send([], Run("r2", RunState.Finished) with { Outcome = outcome });
        await UntilAsync(() => shell.Told.Count > 1);
        Assert.AreEqual(Strings.Get(text), shell.Told[1]);
    }

    [TestMethod]
    public async Task ProcessesThatStayAreAlwaysReported()
    {
        await center.StartAsync(new RunRequest(), Token);
        Send([], Run("r1", RunState.Finished) with { Outcome = RunOutcome.Cancelled, LeftProcesses = ["Payroll (7)"] });
        await UntilAsync(() => shell.Told.Count > 0);

        StringAssert.Contains(shell.Told.Single(), "Payroll (7)");

        await center.StartAsync(new RunRequest(), Token);
        news.Writer.TryWrite(new RunChangesResult
        {
            Number = 2, Output = [], OpenRuns = [], Live = [new LiveCase { RunId = "r2", CaseId = "A-1", Title = "t", View = LiveView.Live, Steps = [] }],
            Runs = [Run("r2", RunState.Finished) with { Outcome = RunOutcome.Incomplete, LeftProcesses = ["Payroll (8)"] }],
        });
        await UntilAsync(() => shell.Told.Count > 1);
        StringAssert.StartsWith(shell.Told[1], Strings.RunIncomplete + Environment.NewLine);
        StringAssert.Contains(shell.Told[1], "Payroll (8)");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TheDebuggerAttachesOrTheRunStops(bool works)
    {
        DebugTarget target = new(7, DateTime.UtcNow, "Tests");
        support.Attaches = works;
        await center.StartAsync(new RunRequest { IsDebug = true }, Token);
        Send([], Run("r1", RunState.WaitingForDebugger) with { Debugger = target });
        await UntilAsync(() => support.Targets.Count == 1 && (works ? center.Open.Single().State == RunState.Running : shell.Told.Count == 1));

        Assert.AreEqual(target, support.Targets.Single());
        Assert.AreEqual(works ? 0 : 1, host.Requests.Count(item => item.Method == ProtocolInfo.StopRunMethod));
        CollectionAssert.AreEqual(new[] { Strings.RunWarning, Strings.DebugExplanation }, shell.Asked);
    }

    [TestMethod]
    public async Task AFailureOfTheDebuggerStopsTheRun()
    {
        support.Failure = new InvalidOperationException("secret");
        await center.StartAsync(new RunRequest { IsDebug = true }, Token);
        Send([], Run("r1", RunState.WaitingForDebugger) with { Debugger = new DebugTarget(7, DateTime.UtcNow, "Tests") });
        await UntilAsync(() => shell.Told.Count == 1);

        Assert.AreEqual(Strings.DebugFailed, shell.Told.Single());

        // The helper process also fails, so the run cannot be stopped.
        Func<string, object, CancellationToken, Task<object>> answer = host.Answer;
        host.Answer = (method, request, token) => method == ProtocolInfo.StopRunMethod ? throw new InvalidOperationException("secret") : answer(method, request, token);
        Send([], Run("r1", RunState.WaitingForDebugger) with { Debugger = new DebugTarget(7, DateTime.UtcNow, "Tests") });
        await UntilAsync(() => log.Messages.Any(message => message.StartsWith("The run was not stopped", StringComparison.Ordinal)));
        Assert.IsFalse(log.Messages.Any(message => message.Contains("secret", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task LimitsInCodeAreShownBeforeDebugging()
    {
        host.Answer = (method, _, _) => method == ProtocolInfo.StartRunMethod
            ? Task.FromResult<object>(Run("r1", RunState.Queued) with { FixedLimits = [new SourcePosition("/p/Suite.cs", 12, 3)] })
            : new TaskCompletionSource<object>().Task;

        await center.StartAsync(new RunRequest { IsDebug = true }, Token);

        StringAssert.EndsWith(shell.Told.Single(), "Suite.cs:12");
    }

    [TestMethod]
    public async Task TheCodeThatDiscardsRecordingsIsNamed()
    {
        support.KeepsVideos = true;
        host.Answer = (method, _, _) => method == ProtocolInfo.StartRunMethod
            ? Task.FromResult<object>(Run("r1", RunState.Queued) with { FixedVideo = [new SourcePosition("/p/Suite.cs", 9, 3)] })
            : new TaskCompletionSource<object>().Task;

        await center.StartAsync(new RunRequest(), Token);

        Assert.IsTrue(((RunRequest)host.Requests.First().Request).KeepsVideo);
        Assert.StartsWith("The recordings of passing runs are not kept", shell.Told.Single());
        StringAssert.EndsWith(shell.Told.Single(), "Suite.cs:9");
    }

    [TestMethod]
    public async Task AnInvalidCaseIsExplained()
    {
        host.Answer = (_, _, _) => throw new HostUnavailableException(HostFailure.Rejected, "x") { ErrorCode = ProtocolErrorCodes.InvalidCase };

        await center.StartAsync(new RunRequest(), Token);

        Assert.AreEqual(Strings.RunNoCases, shell.Told.Single());
        Assert.IsEmpty(center.Open);
    }

    [TestMethod]
    public async Task ACrashOfTheHelperNeverLooksPassed()
    {
        await center.StartAsync(new RunRequest { CaseIds = ["A-1"] }, Token);
        news.Writer.Complete(new HostUnavailableException(HostFailure.Rejected, "x"));
        await UntilAsync(() => shell.Reported.Count == 1);

        Assert.IsEmpty(center.Open);
        Assert.AreEqual((RunState.Finished, RunOutcome.Incomplete), (changes.Last().State, changes.Last().Outcome));
    }

    /// <summary>A short run can end before the answer to its start arrives.</summary>
    [TestMethod]
    public async Task TheEndCanArriveBeforeTheStart()
    {
        await center.StartAsync(new RunRequest { CaseIds = ["A-1"] }, Token);
        Func<string, object, CancellationToken, Task<object>> usual = host.Answer;
        host.Answer = async (method, request, token) =>
        {
            if (method == ProtocolInfo.StartRunMethod)
            {
                Send([], Run("r2", RunState.Finished) with { Outcome = RunOutcome.Passed });
                await StateAsync(RunState.Finished);
            }

            return await usual(method, request, token);
        };

        await center.StartAsync(new RunRequest { CaseIds = ["A-1"] }, Token);

        Assert.AreEqual("r1", center.Open.Single().Id);
        Send([], Run("r1", RunState.Finished));
    }

    [TestMethod]
    public async Task AFailureWithoutARunIsOnlyLogged()
    {
        center.Changed += run =>
        {
            if (run.State == RunState.Finished)
            {
                throw new InvalidOperationException();
            }
        };
        await center.StartAsync(new RunRequest { CaseIds = ["A-1"] }, Token);
        Send([], Run("r1", RunState.Finished) with { Outcome = RunOutcome.Passed });
        await UntilAsync(() => log.Messages.Any(message => message.StartsWith("The run cannot be followed", StringComparison.Ordinal)));
        await Task.Delay(50, Token);

        Assert.IsEmpty(shell.Reported);
    }

    [TestMethod]
    public async Task ARunAfterACrashIsFollowed()
    {
        await center.StartAsync(new RunRequest { CaseIds = ["A-1"] }, Token);
        news.Writer.Complete(new InvalidOperationException());
        await UntilAsync(() => shell.Reported.Count == 1);
        int asked = host.Requests.Count(item => item.Method == ProtocolInfo.RunChangesMethod);

        await center.StartAsync(new RunRequest { CaseIds = ["A-1"] }, Token);

        await UntilAsync(() => host.Requests.Count(item => item.Method == ProtocolInfo.RunChangesMethod) > asked);
    }

    [TestMethod]
    public async Task ANewHelperDoesNotKnowTheOldRuns()
    {
        await center.StartAsync(new RunRequest { CaseIds = ["A-1"] }, Token);
        news.Writer.TryWrite(new RunChangesResult { Number = 5, Runs = [], Output = [], OpenRuns = [] });
        await StateAsync(RunState.Finished);

        Assert.AreEqual(RunOutcome.Incomplete, changes.Last().Outcome);
    }

    [TestMethod]
    public async Task ACaseThatRunsAndWaitsShowsThatItRuns()
    {
        await center.StartAsync([new RunRequest(), new RunRequest()], Token);
        Send([], Run("r1", RunState.Running), Run("r2", RunState.Queued));
        await StateAsync(RunState.Running);

        Assert.AreEqual(RunState.Running, center.StateOf("A-1"));
        Assert.IsNull(center.StateOf("A-9"));
    }

    [TestMethod]
    public void TheMarginJoinsResultsAndRuns()
    {
        CaseResult passed = new(CaseOutcome.Passed, 1000);
        CaseResult failed = new(CaseOutcome.Failed, 1000);
        IReadOnlyList<ScenarioState> states = ScenarioStates.Of(
            [
                new("A-1", 3, passed), new("A-2", 5, null), new("O-1", 8, passed), new("O-2", 8, failed), new("O-3", 12, passed), new("O-4", 12, null),
                new("A-5", 20, passed with { IsOutdated = true }), new("A-6", 25, new CaseResult(CaseOutcome.Skipped, 0)), new("A-7", 30, passed),
                new("A-8", 35, new CaseResult(CaseOutcome.Unknown, 0)),
            ],
            id => id == "A-7" ? RunState.Building : null);

        CollectionAssert.AreEqual(
            new[]
            {
                RunMarkState.Passed, RunMarkState.None, RunMarkState.Failed, RunMarkState.Unknown, RunMarkState.Unknown, RunMarkState.Skipped,
                RunMarkState.Running, RunMarkState.Unknown,
            },
            states.Select(state => state.Mark).ToArray());
        CollectionAssert.AreEqual(
            new[]
            {
                "passed, 1.0 s", "", "1 passed, 1 failed, 2.0 s", "1 passed, 1.0 s", "passed, 1.0 s (outdated)", "skipped, 0.0 s", "compiling", "no result, 0.0 s",
            },
            states.Select(state => state.Text).ToArray());
        RunMark[] marks = ScenarioStates.MarksOf(states);
        Assert.AreEqual("Run O-1, O-2: 1 passed, 1 failed, 2.0 s", marks[2].Text);
        Assert.AreEqual("Run A-2: not run", marks[1].Text);
        Assert.AreEqual(8, marks[2].Line);
    }

    private static RunInfo Run(string id, RunState state) => new() { Id = id, ProjectFile = "/p.csproj", CaseIds = ["A-1"], State = state };

    private void Send(string[] output, params RunInfo[] changed) => news.Writer.TryWrite(new RunChangesResult
    {
        Number = 1,
        Runs = changed,
        Output = output,
        OpenRuns = [.. center.Open.Select(run => run.Id)],
    });

    private Task StateAsync(RunState state) => UntilAsync(() => changes.Any(run => run.State == state));

    private async Task UntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; !condition(); attempt++)
        {
            Assert.IsLessThan(500, attempt, "The state did not change.");
            await Task.Delay(10, Token);
        }
    }

    internal sealed class Support : IRunSupport, IRunOutput
    {
        public bool Wanted { get; set; } = true;

        public bool Attaches { get; set; }

        public bool IsPrepared { get; private set; }

        public Exception? Failure { get; set; }

        public List<RunNotice> TurnedOff { get; } = [];

        public ConcurrentQueue<DebugTarget> Targets { get; } = new();

        public ConcurrentQueue<string> Lines { get; } = new();

        public Task<bool> IsWantedAsync(RunNotice notice, CancellationToken cancellationToken) => Task.FromResult(Wanted);

        public Task TurnOffAsync(RunNotice notice, CancellationToken cancellationToken)
        {
            TurnedOff.Add(notice);
            return Task.CompletedTask;
        }

        public bool KeepsVideos { get; set; }

        public Task<bool> KeepsVideosAsync(CancellationToken cancellationToken) => Task.FromResult(KeepsVideos);

        public Task KeepVideosAsync(CancellationToken cancellationToken)
        {
            KeepsVideos = true;
            return Task.CompletedTask;
        }

        public Task PrepareAsync(CancellationToken cancellationToken)
        {
            IsPrepared = true;
            return Task.CompletedTask;
        }

        public Task<bool> AttachAsync(DebugTarget target, CancellationToken cancellationToken)
        {
            Targets.Enqueue(target);
            return Failure is null ? Task.FromResult(Attaches) : Task.FromException<bool>(Failure);
        }

        public void WriteLine(string line) => Lines.Enqueue(line);
    }
}
