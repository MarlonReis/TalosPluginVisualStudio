using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Live;
using TalosStep.Ide.Host.Processes;
using TalosStep.Ide.Host.Running;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Uses real processes. The shell scripts replace programs that start others.</summary>
[TestClass]
public sealed class RunProcessTests : IDisposable
{
    private static readonly IReadOnlyDictionary<string, string> NoVariables = ImmutableDictionary<string, string>.Empty;

    private static readonly string Sleeper = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "ping.exe") : "/bin/sleep";

    private readonly TestFolder folder = new();
    private readonly ConcurrentQueue<string> lines = new();

    public TestContext TestContext { get; set; } = null!;

    public void Dispose() => folder.Dispose();

    [TestMethod]
    [OSCondition(ConditionMode.Exclude, OperatingSystems.Windows)]
    public async Task InterruptLetsTheProgramCleanUp()
    {
        using IRunProcess process = Start("trap 'echo cleanup $VALUE; exit 7' INT; echo ready; while :; do sleep 0.05; done");
        await LineAsync("ready");

        process.Interrupt();

        Assert.AreEqual(7, await process.Exit.WaitAsync(TestContext.CancellationToken));
        Assert.Contains("cleanup given", lines);
    }

    [TestMethod]
    public async Task EndClosesOnlyTheTreeOfTheRun()
    {
        using Process stranger = Process.Start(Sleeper, SleepOf(60));
        try
        {
            using IRunProcess process = OperatingSystem.IsWindows()
                ? new RunProcessStarter(ProcessTable.Current).Start(new ToolCommand("cmd.exe", ["/c", "ping -n 61 127.0.0.1"], folder.Root), NoVariables, lines.Enqueue)!
                : Start("trap '' INT; sleep 61 & echo child $!; wait");
            int child = OperatingSystem.IsWindows()
                ? await ChildAsync(process, stranger.Id)
                : int.Parse((await LineAsync("child ")).Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture);
            Assert.AreEqual(Path.GetFileNameWithoutExtension(Sleeper), process.FindChild(child)!.Name, ignoreCase: true);
            Assert.IsNull(process.FindChild(stranger.Id));
            Assert.IsNull(process.FindChild(Environment.ProcessId));

            IReadOnlyList<ProcessIdentity> left = process.End();

            Assert.IsEmpty(left);
            await process.Exit.WaitAsync(TestContext.CancellationToken);
            Assert.IsNull(ProcessTable.Current.Find(child));
            Assert.IsFalse(stranger.HasExited);
        }
        finally
        {
            stranger.Kill();
        }
    }

    [TestMethod]
    public async Task ProcessesThatStayAreReported()
    {
        StubbornTable table = new();
        using IRunProcess process = new RunProcessStarter(table).Start(new ToolCommand(Sleeper, SleepOf(1), folder.Root), NoVariables, lines.Enqueue)!;

        CollectionAssert.AreEqual(new[] { "root", "late", "same" }, process.End().Select(item => item.Name).ToArray());
        using IRunProcess hidden = new RunProcessStarter(new EmptyTable()).Start(new ToolCommand(Sleeper, SleepOf(0), folder.Root), NoVariables, lines.Enqueue)!;
        Assert.AreEqual(Path.GetFileNameWithoutExtension(Sleeper), hidden.End().Single().Name);
        Assert.AreEqual(0, await hidden.Exit.WaitAsync(TestContext.CancellationToken));
        Assert.AreEqual(0, await process.Exit.WaitAsync(TestContext.CancellationToken));
    }

    /// <summary>The program can end before its last lines are read. They are longer than one read of the output.</summary>
    [TestMethod]
    [OSCondition(ConditionMode.Exclude, OperatingSystems.Windows)]
    public async Task TheLastLinesAreNotLost()
    {
        int count = 0;
        using IRunProcess process = new RunProcessStarter(ProcessTable.Current).Start(
            new ToolCommand("/bin/sh", ["-c", "for i in 1 2 3 4 5 6 7 8 9 10; do printf '%01000d\\n' $i; done"], folder.Root),
            NoVariables,
            _ =>
            {
                // The program ends while the first line is shown.
                Thread.Sleep(count == 0 ? 1000 : 0);
                count++;
            })!;

        Assert.AreEqual(0, await process.Exit.WaitAsync(TestContext.CancellationToken));
        Assert.AreEqual(10, count);
    }

    /// <summary>The input of this process belongs to the extension. A program that reads must find an end and not wait.</summary>
    [TestMethod]
    [OSCondition(ConditionMode.Exclude, OperatingSystems.Windows)]
    public async Task AProgramHasNoInput()
    {
        using IRunProcess process = new RunProcessStarter(ProcessTable.Current).Start(new ToolCommand("/bin/cat", [], folder.Root), NoVariables, lines.Enqueue)!;

        Assert.AreEqual(0, await process.Exit.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
    }

    [TestMethod]
    public void AMissingProgramDoesNotStart() =>
        Assert.IsNull(new RunProcessStarter(ProcessTable.Current).Start(new ToolCommand(folder.PathOf("none"), [], folder.Root), NoVariables, lines.Enqueue));

    [TestMethod]
    public void AnOldIdentityEndsNoOtherProcess()
    {
        ProcessIdentity self = ProcessTable.Current.Find(Environment.ProcessId)!;

        Assert.IsTrue(ProcessTable.Current.End(self with { StartedUtc = self.StartedUtc.AddMinutes(-1) }));
        Assert.IsTrue(ProcessTable.Current.End(new ProcessIdentity(int.MaxValue, default, "none")));
        Assert.IsNull(ProcessTable.Current.Find(int.MaxValue));
        Assert.Contains(Environment.ProcessId, ProcessTable.Current.Read().Select(item => item.Id));
    }

    [TestMethod]
    public void AProcessOfAnotherUserStays()
    {
        if (Environment.IsPrivilegedProcess && !OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("This user can end every process.");
        }

        // The first process of the system belongs to its administrator. macOS does not even show when it started.
        // Windows protects its own one, with the ID 4, from everybody.
        int first = OperatingSystem.IsWindows() ? 4 : 1;
        Assert.IsFalse(ProcessTable.Current.End(ProcessTable.Current.Find(first) ?? new ProcessIdentity(first, default, "first")));
    }

    /// <summary>Creates, compiles and runs a real test project with the real commands.</summary>
    [TestMethod]
    [Timeout(120_000, CooperativeCancellation = true)]
    public async Task ARealProjectRunsStopsAndWaitsForADebugger()
    {
        string project = folder.Write("Real/Real.csproj", """
            <Project Sdk="MSTest.Sdk/4.5.3">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <EnableMicrosoftTestingExtensionsTrxReport>true</EnableMicrosoftTestingExtensionsTrxReport>
              </PropertyGroup>
              <ItemGroup><Reference Include="FRAMEWORK/TalosStep*.dll" Exclude="FRAMEWORK/TalosStep.Ide*.dll" /></ItemGroup>
            </Project>
            """.Replace("FRAMEWORK", AppContext.BaseDirectory.TrimEnd('/', '\\'), StringComparison.Ordinal));
        folder.Write("Real/T.cs", """
            using System;
            using System.IO;
            using System.Threading;
            using System.Threading.Tasks;
            using TalosStep;
            using TalosStep.Core;
            using Microsoft.VisualStudio.TestTools.UnitTesting;
            [assembly: DoNotParallelize]
            [TestClass]
            public sealed class T
            {
                public TestContext TestContext { get; set; }
                [TestMethod, TestCategory("R-1")]
                public async Task Pass()
                {
                    BusinessPlan plan = Talos.Configure().WithSessions(new Ready()).Build().BusinessCase("R-1");
                    plan.Act(new StepOrigin("Given", "secret", "R.feature", 3), ui => ui.Fill("#Name", "secret"));
                    plan.Check(new StepOrigin("Then", "secret", "R.feature", 4), ui => ui.ShouldDisplay("#Done"));
                    await plan.RunAsync();
                    string path = Path.Combine(AppContext.BaseDirectory, "manifest.json");
                    File.WriteAllText(path, "{}");
                    TestContext.AddResultFile(path);
                }
                [TestMethod, TestCategory("R-2")] public void Fail() => Assert.Fail("message");
                [TestMethod, TestCategory("a (b)-3-0")] public void Skip() => Assert.Inconclusive();
                [TestMethod, TestCategory("R-4")]
                public async Task Slow()
                {
                    Console.Error.WriteLine("slow started");
                    File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "started"), "");
                    try { await Task.Delay(100_000, TestContext.CancellationToken); }
                    finally { Thread.Sleep(1000); File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "cleanup"), ""); }
                }
            }
            public sealed class Ready : IUiSessionFactory, IUiSession
            {
                public ValueTask<IUiSession> OpenAsync(AttemptId attempt, CancellationToken token) => new(this);
                public ValueTask<Probe> TryAsync(Command command, CancellationToken token) => new(Probe.Complete);
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }
            """);
        CaseRunner runner = CaseRunner.CreateDefault();
        Watcher watcher = new();

        RunBoard board = new();
        OutlineStep[] steps = [.. new[] { 3, 4 }.Select(line => new OutlineStep("Given", "text", new SourcePosition("/p/R.feature", line, 1), null))];
        await using LiveSession live = new("r", [new CaseOutline("R-1", "title", "/p/R.feature", [.. steps])], board);
        RunOrder order = new(project, ["R-1", "R-2", "a (b)-3-0"], false, folder.PathOf("1")) { EventPipe = live.PipeName };

        RunReport all = await runner.RunAsync(order, watcher, TestContext.CancellationToken);

        Assert.AreEqual(RunOutcome.Failed, all.Outcome, string.Join('\n', watcher.Lines));
        CollectionAssert.AreEqual(new[] { CaseOutcome.Passed, CaseOutcome.Failed, CaseOutcome.Skipped }, all.Cases.Select(item => item.Outcome).ToArray());
        LiveCase shown = (await board.WaitAsync(0, TestContext.CancellationToken)).Live.Single();
        Assert.AreEqual((LiveView.Live, CaseOutcome.Passed), (shown.View, shown.Outcome));
        CollectionAssert.AreEqual(new[] { "Fill", "Display" }, shown.Steps.SelectMany(step => step.Commands).Select(item => item.Operation).ToArray());
        Assert.IsTrue(File.Exists(Path.Combine(all.Cases[0].EvidenceFolder!, "manifest.json")));
        Assert.AreEqual(RunOutcome.NoTests, (await runner.RunAsync(new RunOrder(project, ["R-9"], false, folder.PathOf("2")), watcher, TestContext.CancellationToken)).Outcome);

        string output = Path.Combine(folder.PathOf("Real"), "bin", "Debug", "net10.0");
        using CancellationTokenSource stop = new();
        Task<RunReport> slow = runner.RunAsync(new RunOrder(project, ["R-4"], false, folder.PathOf("3")), watcher, stop.Token);
        while (!File.Exists(Path.Combine(output, "started")) && !slow.IsCompleted)
        {
            await Task.Delay(50, TestContext.CancellationToken);
        }

        await stop.CancelAsync();
        RunReport stopped = await slow;
        Assert.AreEqual((RunOutcome.Cancelled, CaseOutcome.Cancelled), (stopped.Outcome, stopped.Cases.Single().Outcome));
        Assert.IsTrue(File.Exists(Path.Combine(output, "cleanup")), string.Join('\n', watcher.Lines));
        Assert.IsEmpty(stopped.LeftProcesses);

        using CancellationTokenSource debug = new();
        Task<RunReport> waiting = runner.RunAsync(new RunOrder(project, ["R-1"], true, folder.PathOf("4")), watcher, debug.Token);
        await Task.WhenAny(waiting, watcher.Debugger.Task);
        DebugTarget target = await watcher.Debugger.Task.WaitAsync(TimeSpan.FromSeconds(1), TestContext.CancellationToken);
        Assert.AreEqual("Real", target.Name);
        await debug.CancelAsync();
        Assert.AreEqual(RunOutcome.Cancelled, (await waiting).Outcome);
        Assert.IsNull(ProcessTable.Current.Find(target.ProcessId));
    }

    private IRunProcess Start(string script) => new RunProcessStarter(ProcessTable.Current).Start(
        new ToolCommand("/bin/sh", ["-c", script], folder.Root), new Dictionary<string, string> { ["VALUE"] = "given" }, lines.Enqueue)!;

    /// <summary>Windows has no "sleep" program. The first of several pings does not wait.</summary>
    private static string[] SleepOf(int seconds) => OperatingSystem.IsWindows()
        ? ["-n", (seconds + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "127.0.0.1"]
        : [seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)];

    /// <summary>The "ping" that the run started, and not the one with another ID that the test started.</summary>
    private async Task<int> ChildAsync(IRunProcess process, int stranger)
    {
        while (true)
        {
            foreach (Process item in Process.GetProcessesByName("ping"))
            {
                using (item)
                {
                    if (item.Id != stranger && process.FindChild(item.Id) is not null)
                    {
                        return item.Id;
                    }
                }
            }

            await Task.Delay(50, TestContext.CancellationToken);
        }
    }

    private async Task<string> LineAsync(string start)
    {
        string? line;
        while ((line = lines.FirstOrDefault(item => item.StartsWith(start, StringComparison.Ordinal))) is null)
        {
            await Task.Delay(20, TestContext.CancellationToken);
        }

        return line;
    }

    /// <summary>Shows no process and ends none.</summary>
    private sealed class EmptyTable : IProcessTable
    {
        public IReadOnlyList<(int Id, int Parent)> Read() => [];

        public ProcessIdentity? Find(int id) => null;

        public bool End(ProcessIdentity process) => false;
    }

    /// <summary>The first process has a child, one that ended, one that is older and one of the same moment, and nothing ends.</summary>
    private sealed class StubbornTable : IProcessTable
    {
        private int root;

        public IReadOnlyList<(int Id, int Parent)> Read() => [(-1, root), (-2, root), (-3, root), (-4, root)];

        public ProcessIdentity? Find(int id)
        {
            root = root == 0 ? id : root;
            return id switch
            {
                -1 => new ProcessIdentity(id, DateTime.UnixEpoch.AddDays(2), "late"),
                -2 => null,
                -3 => new ProcessIdentity(id, DateTime.UnixEpoch, "early"),
                -4 => new ProcessIdentity(id, DateTime.UnixEpoch.AddDays(1), "same"),
                _ => new ProcessIdentity(id, DateTime.UnixEpoch.AddDays(1), "root"),
            };
        }

        public bool End(ProcessIdentity process) => false;
    }

    private sealed class Watcher : IRunObserver
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public TaskCompletionSource<DebugTarget> Debugger { get; } = new();

        public void OnState(RunState state, DebugTarget? debugger = null)
        {
            if (debugger is not null)
            {
                Debugger.TrySetResult(debugger);
            }
        }

        public void OnOutput(string line) => Lines.Enqueue(line);
    }
}
