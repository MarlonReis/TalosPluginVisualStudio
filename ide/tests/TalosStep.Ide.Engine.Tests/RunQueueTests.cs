using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Results;
using TalosStep.Ide.Host.Running;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>One run at a time, with every state visible to the client.</summary>
[TestClass]
public sealed class RunQueueTests : IAsyncDisposable
{
    private readonly CodeProject project = new();
    private readonly TestFolder folder = new();
    private readonly FakeRunner runner = new();
    private readonly RunBoard board = new();
    private readonly RunHistory history;
    private readonly RunQueue queue;

    public RunQueueTests()
    {
        project.Write("A.feature", "Feature: A\n@A-1\nScenario: s\nGiven a\n@A-2\nScenario: t\nGiven a");
        history = new RunHistory(folder.Root);
        queue = new RunQueue(runner, history, board, folder.Root, new StepMatcher(), (_, token) => project.ReadAsync(token), path => path == project.PathOf("A.feature") ? project.ProjectFile : null);
    }

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        runner.Gate.Release(100);
        await queue.DisposeAsync();
        runner.Gate.Dispose();
        project.Dispose();
        folder.Dispose();
    }

    [TestMethod]
    public async Task RunsWaitForEachOther()
    {
        RunInfo first = await StartAsync("a-1");
        RunInfo second = await StartAsync();
        await runner.Started.WaitAsync(Token);

        Assert.AreEqual(RunState.Queued, second.State);
        CollectionAssert.AreEqual(new[] { "A-1", "A-2" }, second.CaseIds.ToArray());
        Assert.AreEqual(1, runner.Orders.Count);
        runner.Gate.Release();
        await runner.Started.WaitAsync(Token);
        Assert.AreEqual(RunOutcome.Passed, (await FinishedAsync(first)).Outcome);
        runner.Gate.Release();
        RunInfo done = await FinishedAsync(second);

        Assert.AreEqual(2, runner.Orders.Count);
        Assert.AreEqual(1, runner.Most);
        Assert.AreEqual(2, done.Cases.Count);
        Assert.AreEqual(2, runner.Orders.Select(order => order.Folder).Distinct().Count());
        Assert.AreEqual(folder.PathOf("runs/" + first.Id), runner.Orders[0].Folder);
        Assert.AreEqual(2, history.List(project.ProjectFile, "A-1").Count);
        Assert.IsFalse(queue.Stop(first.Id));

        // The queue is empty now and starts again.
        runner.Gate.Release();
        Assert.AreEqual(RunOutcome.Passed, (await FinishedAsync(await StartAsync("A-2"))).Outcome);
    }

    [TestMethod]
    [DataRow("A-9")]
    [DataRow("A-1|TestCategory!=x")]
    public async Task UnknownCasesNeverRun(string id)
    {
        EngineException failure = await Assert.ThrowsExactlyAsync<EngineException>(() => StartAsync(id));

        Assert.AreEqual(ProtocolErrorCodes.InvalidCase, failure.ErrorCode);
        Assert.IsEmpty(runner.Orders);
    }

    [TestMethod]
    public async Task AProjectWithoutCasesHasNothingToRun()
    {
        File.Delete(project.PathOf("A.feature"));
        project.Write("B.feature", "nothing");
        using CodeProject empty = new();
        await using RunQueue other = new(runner, history, board, folder.Root, new StepMatcher(), (_, token) => empty.ReadAsync(token), _ => null);

        await Assert.ThrowsExactlyAsync<EngineException>(() => other.StartAsync(new RunRequest { ProjectFile = empty.ProjectFile, CaseIds = [] }, Token));
    }

    [TestMethod]
    public async Task ARunLeavesTheQueueWithoutANewResult()
    {
        RunInfo first = await StartAsync("A-1");
        RunInfo second = await StartAsync("A-2");
        await runner.Started.WaitAsync(Token);

        Assert.IsTrue(queue.Stop(second.Id));
        runner.Gate.Release();
        await FinishedAsync(first);
        RunInfo stopped = await FinishedAsync(second);

        Assert.AreEqual((RunOutcome.Cancelled, CaseOutcome.Cancelled, 0), (stopped.Outcome, stopped.Cases.Single().Outcome, stopped.Cases.Single().DurationMs));
        Assert.AreEqual(1, runner.Orders.Count);
        Assert.AreEqual(0, history.List(project.ProjectFile, "A-2").Count);
    }

    [TestMethod]
    public async Task ARunThatStartedReceivesTheStop()
    {
        RunInfo run = await StartAsync("A-1");
        await runner.Started.WaitAsync(Token);

        Assert.IsTrue(queue.Stop(run.Id));

        Assert.AreEqual(RunOutcome.Cancelled, (await FinishedAsync(run)).Outcome);
        Assert.AreEqual(CaseOutcome.Cancelled, history.List(project.ProjectFile, "A-1").Single().Outcome);
    }

    [TestMethod]
    public async Task AFailureOfTheRunnerDoesNotEndTheQueue()
    {
        runner.Failure = new InvalidOperationException("secret");
        RunInfo failed = await FinishedAsync(await StartAsync("A-1"));
        runner.Failure = null;
        runner.Gate.Release();
        RunInfo next = await FinishedAsync(await StartAsync("A-1"));

        Assert.AreEqual((RunOutcome.Incomplete, CaseOutcome.Unknown), (failed.Outcome, failed.Cases.Single().Outcome));
        Assert.AreEqual(RunOutcome.Passed, next.Outcome);
        string output = string.Join('\n', (await board.WaitAsync(0, Token)).Output);
        Assert.Contains("InvalidOperationException", output);
        Assert.DoesNotContain("secret", output);
    }

    [TestMethod]
    public async Task ClosingStopsEverythingFirst()
    {
        RunInfo first = await StartAsync("A-1");
        RunInfo second = await StartAsync("A-2");
        await runner.Started.WaitAsync(Token);

        await queue.DisposeAsync();

        Assert.AreEqual(RunOutcome.Cancelled, (await FinishedAsync(first)).Outcome);
        Assert.AreEqual(RunOutcome.Cancelled, (await FinishedAsync(second)).Outcome);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => StartAsync("A-1"));
    }

    [TestMethod]
    [DataRow("VideoOnFailure", 1)]
    [DataRow("AlwaysRecordVideo", 0)]
    public async Task KeepingTheRecordingsWarnsAboutTheCodeThatWins(string method, int calls)
    {
        project.Write("S.cs", $$"""
            using TalosStep;
            class S { Suite A() => Talos.Configure().Application("app").Evidence(evidence => evidence.{{method}}()).Build(); }
            """);

        RunInfo run = await queue.StartAsync(new RunRequest { ProjectFile = project.ProjectFile, CaseIds = ["A-1"], KeepsVideo = true }, Token);
        await runner.Started.WaitAsync(Token);
        runner.Gate.Release();
        await FinishedAsync(run);

        Assert.AreEqual(calls, run.FixedVideo.Count);
        Assert.IsTrue(runner.Orders[0].KeepsVideo);
        Assert.AreEqual(16, history.List(project.ProjectFile, "A-1")[0].FeatureHash!.Length);
        Assert.IsNull(history.List(project.ProjectFile, "A-1")[0].Revision);
    }

    [TestMethod]
    public async Task ADebugRunShowsItsDebuggerAndTheLimitsInCode()
    {
        string code = project.Write("S.cs", """
            using System;
            using TalosStep;
            class S
            {
                Suite A() => Talos.Configure().Application("app").StepTimeout(TimeSpan.FromSeconds(1)).Build();
            }
            """);
        runner.Debugger = new DebugTarget(5, DateTime.UtcNow, "Probe");
        RunInfo run = await queue.StartAsync(new RunRequest { ProjectFile = project.ProjectFile, CaseIds = ["A-1"], IsDebug = true }, Token);
        await runner.Started.WaitAsync(Token);

        RunInfo waiting = (await board.WaitAsync(0, Token)).Runs.Single();
        Assert.AreEqual((RunState.WaitingForDebugger, runner.Debugger), (waiting.State, waiting.Debugger));
        Assert.IsTrue(waiting.IsDebug);
        Assert.AreEqual(code, run.FixedLimits.Single().Path);
        runner.Gate.Release();
        Assert.IsNull((await FinishedAsync(run)).Debugger);
    }

    [TestMethod]
    [DataRow(null, "A-1 A-2 O-1 O-2")]
    [DataRow(1, "")]
    [DataRow(4, "A-1")]
    [DataRow(6, "A-2")]
    [DataRow(8, "O-1 O-2")]
    [DataRow(13, "O-2")]
    public async Task APlaceInTheFeatureChoosesTheCases(int? line, string expected)
    {
        string feature = project.Write("A.feature", """
            Feature: A
            @A-1
            Scenario: s
              Given a
            @A-2
            Scenario: t
              Given a
            Scenario Outline: o
              Given <x>
              Examples:
                | caseId | x |
                | O-1    | 1 |
                | O-2    | 2 |
            """);
        project.Write("B.feature", "Feature: B\n@B-1\nScenario: s\nGiven a");
        RunRequest request = new() { FeaturePath = feature, Line = line };
        if (expected.Length == 0)
        {
            await Assert.ThrowsExactlyAsync<EngineException>(() => queue.StartAsync(request, Token));
            return;
        }

        RunInfo run = await queue.StartAsync(request, Token);

        Assert.AreEqual(expected, string.Join(' ', run.CaseIds));
        Assert.AreEqual(project.ProjectFile, run.ProjectFile);
    }

    [TestMethod]
    public async Task AFileWithoutProjectHasNoCases()
    {
        EngineException failure = await Assert.ThrowsExactlyAsync<EngineException>(() => queue.StartAsync(new RunRequest { FeaturePath = "/x.feature" }, Token));
        Assert.AreEqual(ProtocolErrorCodes.InvalidDocument, failure.ErrorCode);
        await Assert.ThrowsExactlyAsync<EngineException>(() => queue.StartAsync(new RunRequest(), Token));
    }

    [TestMethod]
    public async Task TheBoardOnlySendsWhatChanged()
    {
        RunBoard small = new(longestOutput: 2, finishedRuns: 1);
        Task<RunChangesResult> waiting = small.WaitAsync(0, Token);
        Assert.IsFalse(waiting.IsCompleted);
        small.Write("1");
        RunChangesResult first = await waiting;
        Assert.AreEqual("1", first.Output.Single());
        Assert.IsEmpty(first.OpenRuns);

        small.Write("2");
        small.Write("3");
        small.Write("4");
        small.Set(Run("a", RunState.Running));
        small.Set(Run("b", RunState.Finished));
        small.Set(Run("c", RunState.Finished));
        RunChangesResult second = await small.WaitAsync(first.Number, Token);

        CollectionAssert.AreEqual(new[] { "3", "4" }, second.Output.ToArray());
        CollectionAssert.AreEqual(new[] { "4" }, (await small.WaitAsync(first.Number + 2, Token)).Output.ToArray());
        CollectionAssert.AreEqual(new[] { "a", "c" }, second.Runs.Select(run => run.Id).ToArray());
        Assert.AreEqual("a", second.OpenRuns.Single());
        small.Write("5");
        RunChangesResult third = await small.WaitAsync(second.Number, Token);
        Assert.IsEmpty(third.Runs);
        Assert.AreEqual("5", third.Output.Single());
        using CancellationTokenSource stop = new();
        Task<RunChangesResult> last = small.WaitAsync(third.Number, stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => last);
    }

    private static RunInfo Run(string id, RunState state) => new() { Id = id, ProjectFile = "p", CaseIds = [], State = state };

    private Task<RunInfo> StartAsync(params string[] ids) =>
        queue.StartAsync(new RunRequest { ProjectFile = project.ProjectFile, CaseIds = ids }, Token);

    private async Task<RunInfo> FinishedAsync(RunInfo run)
    {
        long number = 0;
        while (true)
        {
            RunChangesResult changes = await board.WaitAsync(number, Token);
            number = changes.Number;
            if (changes.Runs.FirstOrDefault(item => item.Id == run.Id && item.State == RunState.Finished) is { } finished)
            {
                return finished;
            }
        }
    }

    private sealed class FakeRunner : ICaseRunner
    {
        private int current;

        public SemaphoreSlim Gate { get; } = new(0);

        public SemaphoreSlim Started { get; } = new(0);

        public List<RunOrder> Orders { get; } = [];

        public int Most { get; private set; }

        public Exception? Failure { get; set; }

        public DebugTarget? Debugger { get; set; }

        public async Task<RunReport> RunAsync(RunOrder order, IRunObserver observer, CancellationToken stop)
        {
            Orders.Add(order);
            Most = Math.Max(Most, ++current);
            observer.OnState(Debugger is null ? RunState.Running : RunState.WaitingForDebugger, Debugger);
            observer.OnOutput("line");
            Started.Release();
            CaseOutcome outcome = CaseOutcome.Passed;
            try
            {
                if (Failure is not null)
                {
                    throw Failure;
                }

                await Gate.WaitAsync(stop);
            }
            catch (OperationCanceledException)
            {
                outcome = CaseOutcome.Cancelled;
            }
            finally
            {
                current--;
            }

            return new RunReport(
                outcome == CaseOutcome.Passed ? RunOutcome.Passed : RunOutcome.Cancelled,
                DateTime.UtcNow,
                [.. order.CaseIds.Select(id => new CaseRun(id, outcome, 1))],
                ImmutableArray<string>.Empty);
        }
    }
}
