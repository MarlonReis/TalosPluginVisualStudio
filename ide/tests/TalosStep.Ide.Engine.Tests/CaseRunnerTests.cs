using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Host.Processes;
using TalosStep.Ide.Engine.Running;
using TalosStep.Ide.Host.Running;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Runs cases with a program that answers what each test says.</summary>
[TestClass]
public sealed class CaseRunnerTests : IDisposable
{
    private const string Help = "  --filter\n  --report-trx\n  --results-directory";

    private readonly TestFolder folder = new();
    private readonly FakeStarter starter = new();
    private readonly Observer observer = new();
    private readonly CancellationTokenSource stop = new();

    private string ProjectFile => folder.PathOf("P/P.csproj");

    public void Dispose()
    {
        stop.Dispose();
        folder.Dispose();
    }

    [TestMethod]
    public async Task TheRecordingOfAPassCanBeKept()
    {
        starter.OnRun = command => WriteTrx(command, ("X-3", "Passed"));

        await NewRunner().RunAsync(Order(false, ["X-3"]) with { KeepsVideo = true }, observer, stop.Token);

        Assert.AreEqual("Always", starter.Variables[^1]["TALOSSTEP_VIDEO"]);
        Assert.IsEmpty(starter.Variables[0]);
    }

    [TestMethod]
    public async Task RunsOnlyTheCaseThatWasAsked()
    {
        starter.OnRun = command => WriteTrx(command, ("X-3", "Passed"));

        RunReport report = await RunAsync(false, "X-3");

        Assert.AreEqual(RunOutcome.Passed, report.Outcome);
        Assert.AreEqual(("X-3", CaseOutcome.Passed, 1500d), (report.Cases[0].CaseId, report.Cases[0].Outcome, report.Cases[0].DurationMs));
        CollectionAssert.AreEqual(
            new[] { "build", ProjectFile, "--nologo", "-nodeReuse:false", "-p:UseSharedCompilation=false" }, starter.Commands[0].Arguments.ToArray());
        CollectionAssert.AreEqual(new[] { "run", "--project", ProjectFile, "--no-build", "--", "--help" }, starter.Commands[1].Arguments.ToArray());
        CollectionAssert.AreEqual(
            new[]
            {
                "run", "--project", ProjectFile, "--no-build", "--", "--filter", "TestCategory=X-3", "--report-trx", "--results-directory",
                folder.PathOf("R/1"),
            },
            starter.Commands[2].Arguments.ToArray());
        Assert.IsTrue(starter.Commands.All(command => command.Program == "/dotnet" && command.Folder == folder.PathOf("P")));
        Assert.IsTrue(starter.Variables.All(variables => variables.Count == 0));
        CollectionAssert.AreEqual(new[] { RunState.Building, RunState.Running }, observer.States);
    }

    [TestMethod]
    [DataRow("Failed", CaseOutcome.Failed, RunOutcome.Failed)]
    [DataRow("Timeout", CaseOutcome.Failed, RunOutcome.Failed)]
    [DataRow("NotExecuted", CaseOutcome.Skipped, RunOutcome.Skipped)]
    public async Task OtherOutcomesAreNotPassed(string text, CaseOutcome expected, RunOutcome summary)
    {
        starter.OnRun = command => WriteTrx(command, ("X-3", text), ("X-4", "Passed"));

        RunReport report = await RunAsync(false, "x-3", "X-4");

        Assert.AreEqual(summary, report.Outcome);
        Assert.AreEqual(expected, report.Cases[0].Outcome);
        Assert.AreEqual(CaseOutcome.Passed, report.Cases[1].Outcome);
    }

    [TestMethod]
    public async Task TheWorstResultOfOneCaseWins()
    {
        starter.OnRun = command => WriteTrx(command, ("X-1", "Passed"), ("X-1", "NotExecuted"), ("X-1", "Failed"));

        Assert.AreEqual(CaseOutcome.Failed, (await RunAsync(false, "X-1")).Cases.Single().Outcome);
    }

    [TestMethod]
    public async Task ABrokenBuildRunsNothing()
    {
        starter.OnBuild = _ => new Answer(1, ["A.cs(1,2): error CS1002: ; expected"]);

        RunReport report = await RunAsync(false, "X-3");

        Assert.AreEqual(RunOutcome.BuildFailed, report.Outcome);
        Assert.AreEqual((CaseOutcome.BuildFailed, 0), (report.Cases.Single().Outcome, report.Cases.Single().DurationMs));
        Assert.AreEqual(1, starter.Commands.Count);
        Assert.AreEqual("A.cs(1,2): error CS1002: ; expected", observer.Lines.Single());
    }

    [TestMethod]
    public async Task AMissingDotnetIsABrokenBuild()
    {
        starter.OnBuild = _ => null;

        Assert.AreEqual(RunOutcome.BuildFailed, (await RunAsync(false, "X-3")).Outcome);
    }

    [TestMethod]
    public async Task NoTestFoundHasItsOwnResult()
    {
        starter.OnRun = _ => new Answer(CaseRunner.NoTestsExitCode);

        RunReport report = await RunAsync(false, "X-3");

        Assert.AreEqual((RunOutcome.NoTests, CaseOutcome.NotFound), (report.Outcome, report.Cases.Single().Outcome));
        Assert.AreEqual(0, report.Cases[0].DurationMs);
    }

    [TestMethod]
    public async Task ACaseWithoutResultIsNeverPassed()
    {
        starter.OnRun = command => WriteTrx(command, ("X-4", "Passed"));

        RunReport report = await RunAsync(false, "X-3", "X-4");

        Assert.AreEqual((RunOutcome.NoTests, CaseOutcome.NotFound), (report.Outcome, report.Cases[0].Outcome));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("<TestRun><Results>")]
    public async Task AMissingOrDamagedFileIsIncomplete(string? text)
    {
        starter.OnRun = command =>
        {
            if (text is not null)
            {
                Directory.CreateDirectory(command.Arguments[^1]);
                File.WriteAllText(Path.Combine(command.Arguments[^1], "a.trx"), text);
            }

            return new Answer(0);
        };

        RunReport report = await RunAsync(false, "X-3");

        Assert.AreEqual((RunOutcome.Incomplete, CaseOutcome.Unknown), (report.Outcome, report.Cases.Single().Outcome));
    }

    [TestMethod]
    public async Task TheOptionsAreCheckedOnceForEachProject()
    {
        starter.OnRun = command => WriteTrx(command, ("X-3", "Passed"));
        CaseRunner runner = NewRunner();

        await runner.RunAsync(Order(false, "X-3"), observer, stop.Token);
        await runner.RunAsync(Order(false, "X-3"), observer, stop.Token);
        Assert.AreEqual(1, starter.Commands.Count(command => command.Arguments[^1] == "--help"));

        // A program that no longer knows an option is checked again.
        Directory.Delete(folder.PathOf("R"), recursive: true);
        starter.OnRun = _ => new Answer(CaseRunner.InvalidOptionExitCode);
        Assert.AreEqual(RunOutcome.Incomplete, (await runner.RunAsync(Order(false, "X-3"), observer, stop.Token)).Outcome);
        starter.OnHelp = _ => new Answer(0, ["--filter-uid --report-trx"]);
        RunReport last = await runner.RunAsync(Order(false, "X-3"), observer, stop.Token);

        Assert.AreEqual((RunOutcome.Unsupported, CaseOutcome.Unknown), (last.Outcome, last.Cases.Single().Outcome));
        Assert.AreEqual("--filter-uid --report-trx", observer.Lines.Last());
    }

    [TestMethod]
    public async Task ALongListUsesMoreCommandsButOneBuild()
    {
        string[] ids = [.. Enumerable.Range(1, 60).Select(number => $"CASE-{number}")];
        starter.OnRun = command => WriteTrx(
            command, [.. command.Arguments[6].Split('|').Select(term => (term["TestCategory=".Length..], "Passed"))]);

        RunReport report = await NewRunner(longestCommand: 700 + folder.Root.Length * 2).RunAsync(Order(false, ids), observer, stop.Token);

        Assert.AreEqual(RunOutcome.Passed, report.Outcome);
        CollectionAssert.AreEqual(ids, report.Cases.Select(item => item.CaseId).ToArray());
        ToolCommand[] runs = [.. starter.Commands.Where(command => command.Arguments.Contains("--filter"))];
        Assert.IsGreaterThan(1, runs.Length);
        Assert.IsTrue(runs.All(command => command.Arguments.Prepend("/dotnet").Sum(CaseFilter.LengthOf) <= 700 + folder.Root.Length * 2));
        Assert.AreEqual(runs.Length, runs.Select(command => command.Arguments[^1]).Distinct().Count());
        Assert.AreEqual(1, starter.Commands.Count(command => command.Arguments[0] == "build"));
    }

    [TestMethod]
    public async Task StopAsksForANormalEndFirst()
    {
        starter.OnRun = command =>
        {
            WriteTrx(command, ("X-1", "Failed", "2020-01-01T00:00:00Z"), ("X-2", "Failed", "2999-01-01T00:00:00Z"), ("X-3", "Passed", "2999-01-01T00:00:00Z"));
            return new Answer(3) { EndsAfterInterrupt = true, Left = [new ProcessIdentity(77, DateTime.UtcNow, "Payroll")] };
        };
        starter.OnStarted = StopWhenRunning;

        RunReport report = await RunAsync(false, "X-1", "X-2", "X-3", "X-4");

        Assert.AreEqual(RunOutcome.Cancelled, report.Outcome);
        CollectionAssert.AreEqual(
            new[] { CaseOutcome.Failed, CaseOutcome.Cancelled, CaseOutcome.Passed, CaseOutcome.Cancelled }, report.Cases.Select(item => item.Outcome).ToArray());
        Assert.AreEqual("Payroll (77)", report.LeftProcesses.Single());
        CollectionAssert.AreEqual(new[] { "interrupt", "end", "dispose" }, starter.Last!.Calls);
        Assert.AreEqual(RunState.Stopping, observer.States[^1]);
    }

    /// <summary>Only a failure after the stop comes from the stop.</summary>
    [TestMethod]
    public async Task AFailureAtTheMomentOfTheStopIsAFailure()
    {
        starter.OnRun = command => WriteTrx(command, ("X-1", "Failed", "2030-01-01T00:00:00Z"), ("X-2", "Failed", "2030-01-01T00:00:01Z")) with { EndsAfterInterrupt = true };
        starter.OnStarted = StopWhenRunning;
        CaseRunner runner = new(starter, "/dotnet", TimeSpan.FromMilliseconds(100)) { Clock = new FixedClock() };

        RunReport report = await runner.RunAsync(Order(false, "X-1", "X-2"), observer, stop.Token);

        CollectionAssert.AreEqual(new[] { CaseOutcome.Failed, CaseOutcome.Cancelled }, report.Cases.Select(item => item.Outcome).ToArray());
    }

    [TestMethod]
    public async Task StopEndsTheProcessesAfterTheLimit()
    {
        starter.OnRun = _ => new Answer(0) { Hangs = true };
        starter.OnStarted = StopWhenRunning;

        RunReport report = await RunAsync(false, "X-1");

        Assert.AreEqual((RunOutcome.Cancelled, CaseOutcome.Cancelled), (report.Outcome, report.Cases.Single().Outcome));
        Assert.AreEqual(0, report.Cases.Single().DurationMs);
        CollectionAssert.AreEqual(new[] { "interrupt", "end", "dispose" }, starter.Last!.Calls);
    }

    [TestMethod]
    [DataRow("build", 1)]
    [DataRow("--help", 2)]
    public async Task StopBeforeTheTestsRunsNone(string moment, int commands)
    {
        starter.OnStarted = command =>
        {
            if (command.Arguments.Contains(moment))
            {
                stop.Cancel();
            }
        };
        starter.OnHelp = _ => new Answer(1) { EndsAfterInterrupt = true };
        starter.OnBuild = _ => new Answer(0) { EndsAfterInterrupt = moment == "build" };

        RunReport report = await RunAsync(false, "X-1");

        Assert.AreEqual((RunOutcome.Cancelled, CaseOutcome.Cancelled), (report.Outcome, report.Cases.Single().Outcome));
        Assert.AreEqual(commands, starter.Commands.Count);
    }

    [TestMethod]
    public async Task StopSkipsTheNextCommands()
    {
        starter.OnRun = _ => new Answer(3) { EndsAfterInterrupt = true };
        starter.OnStarted = StopWhenRunning;

        RunReport report = await NewRunner(longestCommand: 1).RunAsync(Order(false, "X-1", "X-2"), observer, stop.Token);

        Assert.AreEqual(3, starter.Commands.Count);
        Assert.IsTrue(report.Cases.All(item => item is { Outcome: CaseOutcome.Cancelled, DurationMs: 0 }));
        Assert.AreEqual(2, report.Cases.Length);
    }

    [TestMethod]
    public async Task ADebugRunShowsTheProcessThatWaits()
    {
        ProcessIdentity child = new(42, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), "Probe");
        starter.OnRun = command => WriteTrx(command, ("X-1", "Passed")) with
        {
            Lines = ["Waiting for debugger to attach... Process Id: 41, Name: Other", "Waiting for debugger to attach... Process Id: 42, Name: Probe", "done"],
            Child = child,
        };

        RunReport report = await RunAsync(true, "X-1");

        Assert.AreEqual(RunOutcome.Passed, report.Outcome);
        Assert.AreEqual(new DebugTarget(42, child.StartedUtc, "Probe"), observer.Debuggers.Single());
        Assert.AreEqual("1", starter.Variables[^1]["TESTINGPLATFORM_WAIT_ATTACH_DEBUGGER"]);
        Assert.AreEqual(4, starter.Variables[^1].Keys.Count(name => name.StartsWith("TALOSSTEP_", StringComparison.Ordinal) && name.EndsWith("_TIMEOUT_MS", StringComparison.Ordinal)));
        Assert.AreEqual(0, starter.Variables[1].Count);
    }

    [TestMethod]
    public async Task ANormalRunIgnoresTheTextOfADebugger()
    {
        starter.OnRun = command => WriteTrx(command, ("X-1", "Passed")) with
        {
            Lines = ["Waiting for debugger to attach... Process Id: 42, Name: Probe"],
            Child = new ProcessIdentity(42, DateTime.UtcNow, "Probe"),
        };

        await RunAsync(false, "X-1");

        Assert.IsEmpty(observer.Debuggers);
    }

    private static Answer WriteTrx(ToolCommand command, params (string Id, string Outcome)[] results) =>
        WriteTrx(command, [.. results.Select(item => (item.Id, item.Outcome, "2020-01-01T00:00:00Z"))]);

    private static Answer WriteTrx(ToolCommand command, params (string Id, string Outcome, string End)[] results)
    {
        TrxText.Write(command.Arguments[^1], results);
        return new Answer(results.Any(item => item.Outcome == "Failed") ? 2 : 0);
    }

    private void StopWhenRunning(ToolCommand command)
    {
        if (command.Arguments.Contains("--filter"))
        {
            stop.Cancel();
        }
    }

    private RunOrder Order(bool isDebug, params string[] ids) => new(ProjectFile, [.. ids], isDebug, folder.PathOf("R"));

    private CaseRunner NewRunner(int longestCommand = 30_000) => new(starter, "/dotnet", TimeSpan.FromMilliseconds(100), longestCommand);

    private Task<RunReport> RunAsync(bool isDebug, params string[] ids) => NewRunner().RunAsync(Order(isDebug, ids), observer, stop.Token);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class Observer : IRunObserver
    {
        public List<RunState> States { get; } = [];

        public List<DebugTarget> Debuggers { get; } = [];

        public List<string> Lines { get; } = [];

        public void OnState(RunState state, DebugTarget? debugger = null)
        {
            States.Add(state);
            if (debugger is not null)
            {
                Debuggers.Add(debugger);
            }
        }

        public void OnOutput(string line) => Lines.Add(line);
    }

    /// <summary>What one command does.</summary>
    private sealed record Answer(int ExitCode, string[]? Lines = null)
    {
        public bool EndsAfterInterrupt { get; init; }

        public bool Hangs { get; init; }

        public ProcessIdentity? Child { get; init; }

        public ProcessIdentity[] Left { get; init; } = [];
    }

    private sealed class FakeStarter : IRunProcessStarter
    {
        public Func<ToolCommand, Answer?> OnBuild { get; set; } = _ => new Answer(0);

        public Func<ToolCommand, Answer?> OnHelp { get; set; } = _ => new Answer(0, Help.Split('\n'));

        public Func<ToolCommand, Answer?> OnRun { get; set; } = _ => new Answer(0);

        public Action<ToolCommand> OnStarted { get; set; } = _ => { };

        public List<ToolCommand> Commands { get; } = [];

        public List<IReadOnlyDictionary<string, string>> Variables { get; } = [];

        public FakeProcess? Last { get; private set; }

        public IRunProcess? Start(ToolCommand command, IReadOnlyDictionary<string, string> variables, Action<string> write)
        {
            Commands.Add(command);
            Variables.Add(variables);
            Answer? answer = (command.Arguments[0] == "build" ? OnBuild : command.Arguments[^1] == "--help" ? OnHelp : OnRun)(command);
            Last = answer is null ? null : new FakeProcess(answer, write);
            OnStarted(command);
            return Last;
        }
    }

    private sealed class FakeProcess(Answer answer, Action<string> write) : IRunProcess
    {
        private readonly TaskCompletionSource<int> exit = new();
        private bool isWritten;

        public List<string> Calls { get; } = [];

        public Task<int> Exit
        {
            get
            {
                if (!isWritten)
                {
                    isWritten = true;
                    Array.ForEach(answer.Lines ?? [], write);
                    if (!answer.Hangs && !answer.EndsAfterInterrupt)
                    {
                        exit.SetResult(answer.ExitCode);
                    }
                }

                return exit.Task;
            }
        }

        public void Interrupt()
        {
            Calls.Add("interrupt");
            if (answer.EndsAfterInterrupt)
            {
                exit.TrySetResult(answer.ExitCode);
            }
        }

        public IReadOnlyList<ProcessIdentity> End()
        {
            Calls.Add("end");
            return answer.Left;
        }

        public ProcessIdentity? FindChild(int processId) => answer.Child?.Id == processId ? answer.Child : null;

        public void Dispose() => Calls.Add("dispose");
    }
}

/// <summary>Writes files as the test program does.</summary>
internal static class TrxText
{
    public static void Write(string folder, params (string Id, string Outcome, string End)[] results)
    {
        Directory.CreateDirectory(folder);
        string tests = string.Concat(results.Select((item, index) =>
            $"<UnitTestResult testId=\"{index}\" outcome=\"{item.Outcome}\" duration=\"00:00:01.5000000\" endTime=\"{item.End}\" relativeResultsDirectory=\"e{index}\"><ResultFiles><ResultFile path=\"PC\\manifest.json\" /></ResultFiles></UnitTestResult>"));
        string definitions = string.Concat(results.Select((item, index) =>
            $"<UnitTest id=\"{index}\"><TestCategory><TestCategoryItem TestCategory=\"tag\" /><TestCategoryItem TestCategory=\"{item.Id}\" /></TestCategory></UnitTest>"));
        File.WriteAllText(Path.Combine(folder, "a.trx"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <TestSettings><Deployment runDeploymentRoot="D" /></TestSettings>
              <Results>{tests}</Results>
              <TestDefinitions>{definitions}</TestDefinitions>
            </TestRun>
            """);
    }
}
