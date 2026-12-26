using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Evidence;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Live;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;
using TalosStep.VisualStudio.Screens;

namespace TalosStep.VisualStudio.Tests;

/// <summary>The panel of a run, with the messages that the helper process sends.</summary>
[TestClass]
public sealed class LiveModelTests
{
    private readonly CultureInfo language = CultureInfo.CurrentUICulture;
    private readonly CultureInfo numbers = CultureInfo.CurrentCulture;
    private readonly FakeShell shell = new();
    private readonly Channel<RunChangesResult> news = Channel.CreateUnbounded<RunChangesResult>();
    private readonly SemaphoreSlim received = new(0);
    private DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private RunCenter center = null!;
    private LiveModel model = null!;
    private EvidenceModel evidence = null!;
    private object? evidenceRequest;

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestInitialize]
    public async Task CreateAsync()
    {
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        int runs = 0;
        ScriptedHost host = new()
        {
            Answer = async (method, request, token) =>
            {
                if (method == ProtocolInfo.RunChangesMethod)
                {
                    // The center asks again only after it told everyone about the last answer.
                    received.Release();
                    return await news.Reader.ReadAsync(token);
                }

                if (method == ProtocolInfo.ReadEvidenceMethod)
                {
                    evidenceRequest = request;
                    return new EvidenceResult(EvidenceStatus.Interrupted, null);
                }

                return method == ProtocolInfo.StartRunMethod ? Run("r" + ++runs, RunState.Queued) : true;
            },
        };
        RunCenterTests.Support support = new() { Wanted = false };
        HostService service = new(host, new FakeSolutions(new SolutionInfo(Path.Combine(Path.GetTempPath(), "App.sln"), [])));
        center = new RunCenter(service, shell, support, support, new FakeLog());
        evidence = new EvidenceModel(new EvidenceService(new InspectorService(new InspectorHost(host), service, shell), new FrameStore()), shell, center, support);
        model = new LiveModel(center, shell, evidence, () => now);
        await center.StartAsync([new RunRequest(), new RunRequest()], Token);
        await received.WaitAsync(Token);
    }

    [TestCleanup]
    public void Restore()
    {
        model.Dispose();
        evidence.Dispose();
        received.Dispose();
        (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture) = (language, numbers);
    }

    [TestMethod]
    public async Task AStepShowsItsCommandsAndItsRunningTime()
    {
        Assert.AreEqual(Strings.LiveNothing, model.Message);
        await ExecuteAsync(model.OpenEvidence, null);
        await SendAsync([], Run("", RunState.Running));
        Assert.AreEqual((Strings.LiveNothing, 0), (model.Message, shell.EvidenceWindows));
        await SendAsync(Case(
            Step(1, LiveState.Passed, Command(1, "Fill", LiveState.Passed), Command(2, "Click", LiveState.Passed)),
            Step(2, LiveState.Running, Command(3, "Display", LiveState.Running) with { IsCheck = true, LimitMs = 10_000, StartedUtc = now }),
            Step(3, LiveState.NotRun)));
        LiveRow first = model.Rows[0];
        now = now.AddSeconds(4.2);
        model.Tick();

        CollectionAssert.AreEqual(
            new[]
            {
                "Given sentence 1|0.2 s|", " Fill #Name|0.1 s|sent once", " Click #Name|0.1 s|sent once",
                "Given sentence 2|4.2 s|", " ShouldDisplay #Name|4.2 s of 10 s|repeats until it passes", "Given sentence 3|not run|",
            },
            model.Rows.Select(row => $"{row.Keyword} {row.Text}|{row.Time}|{row.Detail}").ToArray());
        Assert.AreEqual("\u2713\u2713\u2713\u25B6\u25B6\u00B7", string.Concat(model.Rows.Select(row => row.Mark)));
        Assert.AreEqual("ShouldDisplay #Name, running, repeats until it passes", model.Rows[4].Name);
        Assert.IsFalse(model.Rows.Any(row => row.Name.EndsWith(", ", StringComparison.Ordinal)));
        Assert.AreEqual((Strings.LiveRunning, "", false), (model.State, model.Message, model.HasEvidence));

        await SendAsync(Case(Step(1, LiveState.Passed, Command(1, "Fill", LiveState.Passed)), Step(2, LiveState.Passed), Step(3, LiveState.NotRun)));
        Assert.AreSame(first, model.Rows[0]);
        Assert.HasCount(4, model.Rows);
    }

    /// <summary>The helper can read a clock that is ahead of the one of the panel.</summary>
    [TestMethod]
    public async Task ACommandThatStartsLaterAddsNoTime()
    {
        await SendAsync(Case(Step(
            1, LiveState.Running, Command(1, "Fill", LiveState.Passed) with { DurationMs = 49.5 }, Command(2, "Click", LiveState.Running) with { StartedUtc = now.AddMinutes(1) })));

        Assert.AreEqual("0.0 s", model.Rows[0].Time);
    }

    [TestMethod]
    public async Task TheClockMovesWithoutTheHelper()
    {
        await SendAsync(Case(Step(1, LiveState.Running, Command(1, "Fixture", LiveState.Running) with { StartedUtc = now })));
        now = now.AddSeconds(2);
        for (int attempt = 0; model.Rows[1].Time != "2.0 s"; attempt++)
        {
            Assert.IsLessThan(300, attempt);
            await Task.Delay(10, Token);
        }

        Assert.AreEqual("Arrange", model.Rows[1].Text);
    }

    [TestMethod]
    public async Task AFailureShowsItsReasonAndTheEvidence()
    {
        await SendAsync(Case(
            Step(1, LiveState.Failed, Command(1, "Value", LiveState.Failed) with { Failure = "TimeoutException" }),
            Step(2, LiveState.NotRun)) with { IsFinished = true, Outcome = CaseOutcome.Failed, EvidenceFolder = "/e" });

        Assert.AreEqual("The time limit ended before the step was done. (TimeoutException)", model.Rows[1].Detail);
        Assert.AreEqual((Strings.Failed, true), (model.State, model.HasEvidence));
        Assert.AreEqual("The step failed. (OddException)", LiveTexts.Failure("OddException"));
        await ExecuteAsync(model.OpenEvidence, null);
        Assert.AreEqual(new EvidenceRequest("/e", "A-1", "/p.csproj"), evidenceRequest);
        Assert.AreEqual((1, Strings.EvidenceInterrupted), (shell.EvidenceWindows, evidence.Message));
        await SendAsync(Case() with { IsFinished = true, Outcome = CaseOutcome.Passed, EvidenceFolder = null });
        await ExecuteAsync(model.OpenEvidence, null);
        Assert.IsFalse(model.HasEvidence);
    }

    [TestMethod]
    public async Task AStepOpensTheFeatureAndACommandItsDefinition()
    {
        LiveStep known = Step(1, LiveState.Passed, Command(1, "Fill", LiveState.Passed)) with { Definition = new SourcePosition("/s.cs", 7, 2) };
        await SendAsync(Case(known, Step(2, LiveState.Passed, Command(2, "Fill", LiveState.Passed)), Step(3, LiveState.Passed) with { Keyword = "", Position = null }));

        foreach (string key in new[] { "0", "0.1", "1.2", "2", "9" })
        {
            await ExecuteAsync(model.Open, key);
        }

        CollectionAssert.AreEqual(new[] { "/a.feature:1:1", "/s.cs:7:2" }, shell.Opened);
        Assert.AreEqual(Strings.LiveNoDefinition, shell.Told.Single());
        Assert.AreEqual(Strings.LiveOther, model.Rows[^1].Text);
    }

    /// <summary>Scenario IDE-007.</summary>
    [TestMethod]
    public async Task ALostChannelIsSaidAndCompletedLater()
    {
        await SendAsync(Case(Step(1, LiveState.Passed), Step(2, LiveState.Unknown, Command(2, "Click", LiveState.Unknown)), Step(3, LiveState.NotRun)) with { View = LiveView.Lost });
        Assert.AreEqual((Strings.LiveLost, Strings.LiveRunning), (model.Message, model.State));
        Assert.AreEqual(Strings.LiveUnknown, model.Rows[2].Time);

        await SendAsync(Case(Step(1, LiveState.Passed), Step(2, LiveState.Passed), Step(3, LiveState.Passed)) with
        {
            View = LiveView.Lost, IsFinished = true, IsFromEvidence = true, Outcome = CaseOutcome.Passed,
        });
        Assert.AreEqual((Strings.LiveLostCompleted, Strings.Passed), (model.Message, model.State));
    }

    [TestMethod]
    [DataRow(LiveView.Lost, false, nameof(Strings.LiveLostIncomplete))]
    [DataRow(LiveView.Unavailable, true, nameof(Strings.LiveUnavailableCompleted))]
    [DataRow(LiveView.Unavailable, false, nameof(Strings.LiveUnavailable))]
    public async Task TheSourceOfTheStepsIsSaid(LiveView view, bool isFromEvidence, string text)
    {
        await SendAsync(Case() with { View = view, IsFinished = true, IsFromEvidence = isFromEvidence, Outcome = CaseOutcome.Passed });

        Assert.AreEqual(Strings.Get(text), model.Message);
    }

    [TestMethod]
    public async Task ARunThatEndsLeavesNothingRunning()
    {
        await SendAsync(Case(Step(1, LiveState.Running, Command(1, "Click", LiveState.Running) with { StartedUtc = now })));
        await SendAsync([], Run("r1", RunState.Finished));

        Assert.AreEqual((Strings.UnknownResult, Strings.LiveLostIncomplete), (model.State, model.Message));
        Assert.IsTrue(model.Rows.All(row => row.Node.State == LiveState.Unknown));
    }

    [TestMethod]
    public async Task ThePanelFollowsTheRunUntilTheUserChooses()
    {
        LiveCase first = Case(Step(1, LiveState.Running)) with { CaseId = "A-1" };
        LiveCase second = first with { CaseId = "A-2", View = LiveView.Waiting };
        await SendAsync(first, second);
        Assert.AreEqual("A-1", model.Selected);
        await SendAsync(first with { IsFinished = true, Outcome = CaseOutcome.Passed }, second with { View = LiveView.Live });
        Assert.AreEqual("A-2", model.Selected);

        model.Selected = "A-1";
        await SendAsync(second with { View = LiveView.Live });
        Assert.AreEqual("A-1", model.Selected);
        model.Selected = null!;
        await SendAsync(second with { View = LiveView.Live });
        Assert.AreEqual(("A-1", Strings.Passed), (model.Selected, model.State));
        CollectionAssert.AreEqual(new[] { "A-1  title", "A-2  title" }, model.Cases.Select(item => item.Text).ToArray());

        await SendAsync(second with { RunId = "r2" });
        Assert.AreEqual(("A-2", 1), (model.Selected, model.Cases.Count));
        await SendAsync([], Run("r1", RunState.Finished));
        Assert.AreEqual(Strings.LiveRunning, model.State);
        await ExecuteAsync(model.Stop, null);
        Assert.IsEmpty(shell.Reported);
    }

    [TestMethod]
    public async Task ACaseThatWaitsSaysWhatItsRunDoes()
    {
        LiveCase waiting = Case() with { View = LiveView.Waiting };
        await SendAsync(waiting with { CaseId = "A-5" });
        Assert.AreEqual(Strings.LiveRunning, model.State);
        await SendAsync(waiting with { RunId = "r2" });
        Assert.AreEqual(Strings.Get("StateQueued"), model.State);

        // The case on screen waits, so the first one that runs takes its place.
        await SendAsync(waiting with { RunId = "r2", CaseId = "A-2", View = LiveView.Live });
        Assert.AreEqual("A-2", model.Selected);
        await SendAsync(waiting with { RunId = "unknown" });
        Assert.AreEqual("A-1", model.Selected);
    }

    /// <summary>For example, a .bat file in BeforeLaunch. The framework refuses it and starts nothing.</summary>
    [TestMethod]
    public async Task ACaseThatFailsBeforeTheLaunchSaysWhatToCheck()
    {
        LiveCase failed = Case(Step(1, LiveState.NotRun)) with { Outcome = CaseOutcome.Failed };
        await SendAsync(failed);
        Assert.AreEqual(string.Empty, model.Cause);
        failed = failed with { IsFinished = true };
        await SendAsync(failed);
        Assert.AreEqual((Strings.Failed, Strings.LiveNotLaunched), (model.State, model.Cause));
        StringAssert.Contains(model.Cause, "cmd.exe");

        LiveProcess application = new() { Phase = LifecyclePhase.Application, Order = 1, State = "Started" };
        LiveCase[] started =
        [
            failed with { Outcome = CaseOutcome.Passed },
            failed with { EvidenceFolder = "/evidence" },
            failed with { Processes = [application] },
            failed with { Steps = [Step(1, LiveState.Failed, Command(1, "Click", LiveState.Failed))] },
        ];
        foreach (LiveCase item in started)
        {
            await SendAsync(item);
            Assert.AreEqual(string.Empty, model.Cause);
        }
    }

    [TestMethod]
    public async Task TheLifecycleHasFourColumns()
    {
        await SendAsync(Case() with
        {
            Cause = "CommandFailed",
            Processes =
            [
                new() { Phase = LifecyclePhase.Before, Order = 1, FileName = "seed.exe", State = "InvalidOperationException", ProcessId = 5, DurationMs = 1200, ExitCode = 3, Cause = "CommandFailed", IsFailure = true, IsFirstFailure = true },
                new() { Phase = LifecyclePhase.Cleanup, Order = 1, State = "ExitUnconfirmed", Cause = "ProcessExitUnconfirmed", IsFailure = true },
                new() { Phase = LifecyclePhase.Cleanup, Order = 2, State = "TimeoutException", IsFailure = true },
                new() { Phase = LifecyclePhase.Cleanup, Order = 3, State = "Exited" },
            ],
        });

        CollectionAssert.AreEqual(new[] { "Before", "Application", "After", "Cleanup" }, model.Phases.Select(phase => phase.Title).ToArray());
        CollectionAssert.AreEqual(
            new[] { "", Strings.PhaseApplicationBlocked, Strings.PhaseAfterEmpty, "" }, model.Phases.Select(phase => phase.Empty).ToArray());
        ProcessRow seed = model.Phases[0].Rows.Single();
        Assert.AreEqual(("seed.exe", "failed", "PID 5, 1.2 s, exit code 3", "Cause", true), (seed.Name, seed.State, seed.Facts, seed.Rank, seed.IsCause));
        StringAssert.StartsWith(seed.Explanation, "CommandFailed: ");
        Assert.AreEqual(seed.Explanation, model.Cause);
        CollectionAssert.AreEqual(
            new[] { "Wait|exit not confirmed|0.0 s|Secondary", "Wait|failed|0.0 s|Secondary", "Wait|closed|0.0 s|" },
            model.Phases[3].Rows.Select(row => $"{row.Name}|{row.State}|{row.Facts}|{row.Rank}").ToArray());
        StringAssert.EndsWith(model.Phases[3].Rows[1].Explanation, "(TimeoutException)");
        Assert.AreEqual("", model.Phases[3].Rows[2].Explanation);
        await SendAsync(Case());
        Assert.AreEqual(Strings.PhaseApplicationEmpty, model.Phases[1].Empty);
        Assert.IsFalse(typeof(ProcessRow).GetProperties().Any(property => property.PropertyType == typeof(AsyncCommand)));
    }

    [TestMethod]
    [DataRow("CommandFailed")]
    [DataRow("CommandTimeout")]
    [DataRow("DependencyExited")]
    [DataRow("DependencyTimeout")]
    [DataRow("ApplicationFailed")]
    [DataRow("ApplicationForcedExit")]
    [DataRow("ProcessExitUnconfirmed")]
    [DataRow("ApplicationAlreadyRunning")]
    public void EveryCauseIsExplainedInBothLanguages(string code)
    {
        string english = LiveTexts.Cause(code)!;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("pt-BR");
        string portuguese = LiveTexts.Cause(code)!;

        StringAssert.StartsWith(english, code + ": ");
        StringAssert.StartsWith(portuguese, code + ": ");
        Assert.AreNotEqual(english, portuguese);
        Assert.IsNull(LiveTexts.Cause("secret"));
    }

    [TestMethod]
    [DataRow("Missing", "ShouldNotDisplay #Name")]
    [DataRow("Enabled", "ShouldBeEnabled #Name")]
    [DataRow("Value", "ShouldHaveValue #Name")]
    [DataRow("Screenshot", "CaptureScreenshot #Name")]
    [DataRow("SelectRow", "SelectRow #Name")]
    public void CommandsHaveTheirNamesInCode(string operation, string expected) =>
        Assert.AreEqual(expected, LiveTexts.Command(Command(1, operation, LiveState.Passed)));

    [TestMethod]
    public async Task ALongCaseIsShownFast()
    {
        LiveStep[] steps = [.. Enumerable.Range(1, 500).Select(line => Step(line, LiveState.Passed, Command(line, "Click", LiveState.Passed)))];
        await SendAsync(Case(steps));
        Stopwatch clock = Stopwatch.StartNew();
        await SendAsync(Case([.. steps, Step(501, LiveState.Running, Command(501, "Click", LiveState.Running))]));
        clock.Stop();

        Console.WriteLine($"One more step after 500: {clock.Elapsed.TotalMilliseconds:0.0} ms.");
        Assert.HasCount(1002, model.Rows);
        Assert.IsLessThan(300, clock.Elapsed.TotalMilliseconds);
    }

    private static LiveCase Case(params LiveStep[] steps) => new() { RunId = "r1", CaseId = "A-1", Title = "title", View = LiveView.Live, Steps = steps };

    private static LiveStep Step(int line, LiveState state, params LiveCommand[] commands) => new()
    {
        Keyword = "Given", Text = "sentence " + line, Position = new SourcePosition("/a.feature", line, 1), State = state, Commands = commands,
        DurationMs = commands.Sum(item => item.DurationMs),
    };

    private static LiveCommand Command(int order, string operation, LiveState state) =>
        new() { Order = order, Operation = operation, Selector = "#Name", State = state, DurationMs = 100 };

    private static RunInfo Run(string id, RunState state) => new() { Id = id, ProjectFile = id == "r1" ? "/p.csproj" : $"/{id}.csproj", CaseIds = ["A-1"], State = state };

    private Task ExecuteAsync(AsyncCommand command, object? parameter) => ((IAsyncCommand)command).ExecuteAsync(parameter, null!, Token);

    private Task SendAsync(params LiveCase[] cases) => SendAsync(cases, []);

    private async Task SendAsync(IReadOnlyList<LiveCase> cases, params RunInfo[] runs)
    {
        news.Writer.TryWrite(new RunChangesResult { Number = 1, Runs = runs, Output = [], OpenRuns = [.. center.Open.Select(run => run.Id)], Live = cases });
        Assert.IsTrue(await received.WaitAsync(TimeSpan.FromSeconds(10), Token));
    }
}
