using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Core;
using TalosStep.Ide.Engine.Live;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Host.Running;
using TalosStep.Ide.Protocol;
using TalosStep.Lifecycle;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>The live view of a case: events of the real framework, a channel that breaks, and the evidence that completes it.</summary>
[TestClass]
public sealed class LiveTests : IDisposable
{
    private const string Feature = "/p/Login.feature";

    private static readonly LiveAttempt Attempt = new("run-1", "A-1", 1);

    private readonly TestFolder folder = new();
    private readonly RunBoard board = new();

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    public void Dispose() => folder.Dispose();

    [TestMethod]
    public async Task OutlinesHaveTheSentencesAndTheirDefinitions()
    {
        using CodeProject project = new();
        project.Write("A.feature", """
            Feature: A
            Scenario Outline: open <file>
              Given the file <file>
              When nothing knows this
              Examples:
                | caseId | file |
                | O-1    | a    |
                | O-2    | b    |
            """);
        project.Write("B.feature", "Feature: B\n@B-1\nScenario: other\nGiven x");
        string code = project.Write("S.cs", """
            using System.Threading.Tasks;
            using TalosStep.Gherkin;
            class S
            {
                static Bindings<S> All() => new Bindings<S>().Given("the file {name}", (s, v, t) => Task.CompletedTask);
            }
            """);

        CaseOutline outline = CaseOutline.Read(await project.ReadAsync(Token), ["o-2"], new StepMatcher(), Token).Single();

        Assert.AreEqual(("O-2", "open b"), (outline.CaseId, outline.Title));
        CollectionAssert.AreEqual(new[] { "Given|the file b|3|1", "When|nothing knows this|4|1" }, outline.Steps.Select(step => $"{step.Keyword}|{step.Text}|{step.Position.Line}|{step.Position.Column}").ToArray());
        Assert.IsNull(outline.Steps[1].Definition);
        Assert.IsTrue(outline.Steps[0].Definition is null || outline.Steps[0].Definition!.Path == code);
    }

    [TestMethod]
    public async Task ARunOfTheRealFrameworkIsShownStepByStep()
    {
        TaskCompletionSource release = new();
        await using LiveSession session = new("r", [Outline(3)], board);
        PlanRunner runner = new(new Ready(), new RunLimits(), TimeProvider.System) { Observer = EventSender.From(session.PipeName, []) };
        Command[] commands = [Step(Operation.Fill, 1), Step(Operation.Click, 1), Step(Operation.Fixture, 2) with { Fixture = _ => release.Task }, Step(Operation.Display, 3)];

        Task<RunResult> running = runner.ExecuteAsync(new AttemptId("run-1", "A-1", 1), commands, Token);
        LiveCase middle = await CaseAsync(item => item.Steps[1].State == LiveState.Running);

        Assert.AreEqual((LiveView.Live, false), (middle.View, middle.IsFinished));
        CollectionAssert.AreEqual(new[] { LiveState.Passed, LiveState.Running, LiveState.NotRun }, middle.Steps.Select(step => step.State).ToArray());
        CollectionAssert.AreEqual(new[] { "Fill", "Click" }, middle.Steps[0].Commands.Select(item => item.Operation).ToArray());
        Assert.AreEqual(middle.Steps[0].Commands.Sum(item => item.DurationMs), middle.Steps[0].DurationMs);
        Assert.AreEqual(10_000, middle.Steps[0].Commands[0].LimitMs);
        Assert.IsNull(middle.Steps[1].Commands[0].LimitMs);
        release.SetResult();
        await running;
        LiveCase end = await CaseAsync(item => item.IsFinished);
        Assert.IsTrue(end.Steps.All(step => step.State == LiveState.Passed));
        Assert.IsTrue(end.Steps[2].Commands[0].IsCheck);
        Assert.AreEqual(CaseOutcome.Passed, end.Outcome);

        session.Finish([new CaseRun("A-1", CaseOutcome.Failed, 5) { EvidenceFolder = folder.Root }]);
        LiveCase final = await CaseAsync(item => item.Outcome == CaseOutcome.Failed);
        Assert.AreEqual((LiveView.Live, false, folder.Root), (final.View, final.IsFromEvidence, final.EvidenceFolder));
    }

    /// <summary>Scenario IDE-007.</summary>
    [TestMethod]
    public async Task ALostChannelIsCompletedFromTheEvidence()
    {
        await using LiveSession session = new("r", [Outline(5)], board);
        using (NamedPipeClientStream pipe = await ConnectAsync(session))
        {
            await SendAsync(pipe, Event(1, LiveEventKind.AttemptStarted), Started(2, 1), Finished(3, 1), Started(4, 2), Finished(5, 2), Started(6, 3));
            await CaseAsync(item => item.Steps[2].State == LiveState.Running);
        }

        LiveCase lost = await CaseAsync(item => item.View == LiveView.Lost);
        Assert.IsFalse(lost.IsFinished);
        CollectionAssert.AreEqual(
            new[] { LiveState.Passed, LiveState.Passed, LiveState.Unknown, LiveState.NotRun, LiveState.NotRun }, lost.Steps.Select(step => step.State).ToArray());

        WriteEvidence(5, Outcome.Passed);
        session.Finish([new CaseRun("A-1", CaseOutcome.Passed, 5) { EvidenceFolder = folder.Root }]);
        LiveCase end = await CaseAsync(item => item.IsFinished);
        Assert.AreEqual((LiveView.Lost, true, CaseOutcome.Passed), (end.View, end.IsFromEvidence, end.Outcome));
        Assert.IsTrue(end.Steps.All(step => step is { State: LiveState.Passed, DurationMs: 20 }));
        CollectionAssert.AreEqual(
            new[] { "Before:Passed:seed.exe", "Application:Exited:app.exe", "Cleanup:Exited:server.exe" },
            end.Processes.Select(item => $"{item.Phase}:{item.State}:{item.FileName}").ToArray());
    }

    [TestMethod]
    [DataRow(true, LiveView.Unavailable)]
    [DataRow(false, LiveView.Unavailable)]
    public async Task ARunWithoutEventsStillShowsItsEvidence(bool hasEvidence, LiveView expected)
    {
        await using LiveSession session = new("r", [Outline(2)], board);
        Assert.AreEqual(LiveView.Waiting, (await CaseAsync(_ => true)).View);
        if (hasEvidence)
        {
            WriteEvidence(1, Outcome.TimedOut);
        }

        session.Finish([new CaseRun("A-1", CaseOutcome.Failed, 5) { EvidenceFolder = hasEvidence ? folder.Root : null }]);

        LiveCase end = await CaseAsync(item => item.IsFinished);
        Assert.AreEqual((expected, hasEvidence, CaseOutcome.Failed), (end.View, end.IsFromEvidence, end.Outcome));
        CollectionAssert.AreEqual(
            new[] { hasEvidence ? LiveState.Failed : LiveState.NotRun, LiveState.NotRun }, end.Steps.Select(step => step.State).ToArray());
    }

    [TestMethod]
    public async Task RepeatedLateAndForeignEventsChangeNothing()
    {
        await using LiveSession session = new("r", [Outline(2)], board);
        LiveAttempt second = Attempt with { RunId = "run-2" };
        session.Receive(Finished(3, 1));
        session.Receive(Started(2, 1));
        session.Receive(Finished(3, 1) with { State = "TimeoutException" });
        session.Receive(Event(9, LiveEventKind.AttemptStarted) with { Attempt = Attempt with { CaseId = "B-1" } });
        session.Receive(Started(4, 2) with { Attempt = second });
        LiveCase first = await CaseAsync(_ => true);
        Assert.AreEqual((LiveState.Passed, 20d), (first.Steps[0].State, first.Steps[0].DurationMs));
        Assert.AreEqual(LiveState.NotRun, first.Steps[1].State);

        // A new attempt of the same case starts from zero, and the old one cannot come back.
        session.Receive(Event(1, LiveEventKind.AttemptStarted) with { Attempt = second });
        session.Receive(Started(4, 2));
        LiveCase next = await CaseAsync(_ => true);
        Assert.IsTrue(next.Steps.All(step => step.State == LiveState.NotRun));

        // The end came but the third event is missing, and there are no files to complete it.
        session.Receive(Started(2, 1) with { Attempt = second });
        session.Receive(Event(4, LiveEventKind.AttemptFinished) with { Attempt = second, State = "Cancelled", Manifest = folder.PathOf("manifest.json") });
        LiveCase gap = await CaseAsync(_ => true);
        Assert.AreEqual((LiveState.Unknown, CaseOutcome.Cancelled, folder.Root), (gap.Steps[0].State, gap.Outcome, gap.EvidenceFolder));
        session.Finish([new CaseRun("A-1", CaseOutcome.Cancelled, 0)]);
        Assert.AreEqual(LiveView.Lost, (await CaseAsync(_ => true)).View);
        session.Receive(Started(3, 1) with { Attempt = second });
        Assert.AreEqual(LiveState.Unknown, (await CaseAsync(_ => true)).Steps[0].State);
    }

    [TestMethod]
    public async Task ALargeRunShowsOnlyTheCasesThatSentSomething()
    {
        CaseOutline[] many = [.. Enumerable.Range(0, LiveSession.MostWaiting + 1).Select(index => Outline(1) with { CaseId = "A-" + index })];
        await using LiveSession session = new("r", [.. many], board);
        session.Receive(Started(1, 1));
        Assert.AreEqual("A-1", (await board.WaitAsync(0, Token)).Live.Single().CaseId);

        session.Finish(many.Select(item => new CaseRun(item.CaseId, CaseOutcome.Passed, 0)));

        LiveCase ended = (await board.WaitAsync(0, Token)).Live.Single();
        session.Receive(Started(1, 1) with { Attempt = new LiveAttempt("other", "A-1", 9) });
        session.Receive(Event(1, LiveEventKind.AttemptStarted) with { Attempt = new LiveAttempt("other", "A-1", 9) });
        Assert.AreSame(ended, (await board.WaitAsync(0, Token)).Live.Single());
        RunBoard both = new();
        both.Set(new LiveCase { RunId = "r", CaseId = "1", Title = "" });
        both.Set(new LiveCase { RunId = "r", CaseId = "2", Title = "" });
        both.Set(new LiveCase { RunId = "s", CaseId = "2", Title = "" });
        Assert.HasCount(3, (await both.WaitAsync(0, Token)).Live);
        Assert.AreEqual("s", (await both.WaitAsync(2, Token)).Live.Single().RunId);
        RunBoard small = new(liveCases: 1);
        small.Set(new LiveCase { RunId = "r", CaseId = "1", Title = "" });
        small.Set(new LiveCase { RunId = "r", CaseId = "2", Title = "" });
        small.Set(new LiveCase { RunId = "s", CaseId = "2", Title = "" });
        Assert.AreEqual("s", (await small.WaitAsync(0, Token)).Live.Single().RunId);
    }

    [TestMethod]
    public async Task ARunAtTheLimitShowsEveryCase()
    {
        CaseOutline[] all = [.. Enumerable.Range(0, LiveSession.MostWaiting).Select(index => Outline(1) with { CaseId = "A-" + index })];
        await using LiveSession session = new("r", [.. all], board);
        LiveCase last = (await board.WaitAsync(0, Token)).Live[^1];
        Assert.AreEqual((all[^1].CaseId, LiveView.Waiting), (last.CaseId, last.View));

        session.Finish(all.Select(item => new CaseRun(item.CaseId, CaseOutcome.Passed, 0)));

        Assert.IsTrue((await board.WaitAsync(0, Token)).Live.All(item => item.IsFinished));
    }

    [TestMethod]
    public async Task AnEventCanArriveInParts()
    {
        await using LiveSession session = new("r", [Outline(2)], board);
        using NamedPipeClientStream pipe = await ConnectAsync(session);
        byte[] bytes = [.. new[] { Started(1, 1), Finished(2, 1), Started(3, 2) }.SelectMany(item =>
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(item, System.Text.Json.JsonSerializerOptions.Web).Append((byte)'\n'))];
        int first = Array.IndexOf(bytes, (byte)'\n') + 9;

        await pipe.WriteAsync(bytes.AsMemory(0, first), Token);
        await CaseAsync(item => item.Steps[0].State == LiveState.Running);
        await pipe.WriteAsync(bytes.AsMemory(first), Token);

        LiveCase end = await CaseAsync(item => item.Steps[1].State == LiveState.Running);
        Assert.AreEqual(LiveState.Passed, end.Steps[0].State);
    }

    [TestMethod]
    public async Task AReaderAcceptsTheNextProgramAndIgnoresGarbage()
    {
        await using LiveSession session = new("r", [Outline(2)], board);
        using (NamedPipeClientStream pipe = await ConnectAsync(session))
        {
            await pipe.WriteAsync(Encoding.UTF8.GetBytes("\nnot json\n{}\n"), Token);
            await SendAsync(pipe, Started(1, 1));
            await CaseAsync(item => item.View == LiveView.Live);
            try
            {
                await pipe.WriteAsync(new byte[LiveSession.LongestLine + 1], Token);
            }
            catch (IOException)
            {
                // The reader closed first.
            }
        }

        await CaseAsync(item => item.View == LiveView.Lost);
        using NamedPipeClientStream next = await ConnectAsync(session);
        await SendAsync(next, Finished(2, 1), Event(3, LiveEventKind.AttemptFinished) with { State = "Passed" });
        Assert.AreEqual(LiveView.Live, (await CaseAsync(item => item.IsFinished)).View);
        next.Dispose();
        await Task.Delay(50, Token);
        Assert.AreEqual(LiveView.Live, (await CaseAsync(_ => true)).View);
    }

    [TestMethod]
    public async Task TooManyEventsAreLeftToTheFiles()
    {
        await using LiveSession session = new("r", [Outline(1)], board, mostEvents: 3);
        session.Receive(Event(1, LiveEventKind.AttemptStarted));
        session.Receive(Event(2, LiveEventKind.Lifecycle));
        session.Receive(Event(3, LiveEventKind.Lifecycle));

        session.Receive(Started(4, 1));

        Assert.AreEqual(LiveState.NotRun, (await CaseAsync(_ => true)).Steps[0].State);
    }

    [TestMethod]
    [DataRow("""{"version":2,"attempt":{"runId":"r","caseId":"c","number":1},"sequence":1,"type":"attemptStarted"}""")]
    [DataRow("""{"version":1,"attempt":{"runId":"r","caseId":"c","number":1},"sequence":0,"type":"attemptStarted"}""")]
    [DataRow("""{"version":1,"attempt":{"runId":"r","number":1},"sequence":1,"type":"attemptStarted"}""")]
    [DataRow("""{"version":1,"attempt":{"caseId":"r","number":1},"sequence":1,"type":"attemptStarted"}""")]
    [DataRow("""{"version":1,"attempt":null,"sequence":1,"type":"attemptStarted"}""")]
    [DataRow("""{"version":1,"attempt":{"runId":"r","caseId":"c","number":1},"sequence":1,"type":"other"}""")]
    [DataRow("""{"version":1,"attempt":{"runId":"r","caseId":"c","number":1},"sequence":1,"type":0}""")]
    [DataRow("null")]
    [DataRow("[")]
    public void UnknownLinesAreIgnored(string line) => Assert.IsNull(LiveEvent.Parse(Encoding.UTF8.GetBytes(line)));

    [TestMethod]
    public void TheFirstFailureIsTheCause()
    {
        LiveCase before = Build(
            Process(1, "Before", 1, "InvalidOperationException", cause: "CommandFailed", exit: 3),
            Process(2, "Cleanup", 1, "ExitUnconfirmed", cause: "ProcessExitUnconfirmed"),
            Event(3, LiveEventKind.AttemptFinished) with { State = "Failed" });
        CollectionAssert.AreEqual(new[] { (true, true), (true, false) }, before.Processes.Select(item => (item.IsFailure, item.IsFirstFailure)).ToArray());
        Assert.AreEqual(("CommandFailed", CaseOutcome.Failed), (before.Cause, before.Outcome));

        LiveCase step = Build(
            Process(1, "Application", 1, "Started"),
            Finished(2, 1) with { State = "TimeoutException" },
            Process(3, "Application", 1, "ForcedExit", exit: -1),
            Process(4, "After", 1, "TimeoutException"),
            Process(5, "Other", 1, "Passed"),
            Process(6, "7", 1, "Passed"),
            Event(7, LiveEventKind.AttemptFinished) with { State = "TimedOut", Manifest = "relative/manifest.json" });
        CollectionAssert.AreEqual(
            new[] { ("ForcedExit", "ApplicationForcedExit", false), ("TimeoutException", null, false) },
            step.Processes.Select(item => (item.State, item.Cause, item.IsFirstFailure)).ToArray());
        Assert.AreEqual(("TimeoutException", LiveState.Failed), (step.Steps[0].Commands[0].Failure, step.Steps[0].State));
        Assert.IsNull(step.EvidenceFolder);

        LiveCase exit = Build(Process(1, "Application", 1, "Exited", exit: 5), Process(2, "Cleanup", 1, "ForcedExit"), Process(3, "Before", 1, null));
        CollectionAssert.AreEqual(new[] { "ApplicationFailed", null, null }, exit.Processes.Select(item => item.Cause).ToArray());
        CollectionAssert.AreEqual(new[] { true, false, true }, exit.Processes.Select(item => item.IsFailure).ToArray());
        Assert.IsFalse(Build(Process(1, "Application", 1, "Exited", exit: 0)).Processes[0].IsFailure);
        Assert.AreEqual("AttemptTimeout", Build(Event(1, LiveEventKind.AttemptFinished) with { State = "Failed", Cause = "AttemptTimeout" }).Cause);
    }

    [TestMethod]
    public void StepsWithoutCommandsAndCommandsWithoutSteps()
    {
        LiveCase item = Build(
            Finished(1, 2),
            Finished(2, 3) with { Order = 3, Line = 99 },
            Finished(3, 3) with { Order = 4, Source = "Other.feature", Operation = null, Selector = null },
            Finished(4, 3) with { Order = 5, Line = null });

        CollectionAssert.AreEqual(new[] { LiveState.Passed, LiveState.Passed, LiveState.NotRun, LiveState.Passed }, item.Steps.Select(step => step.State).ToArray());
        Assert.AreEqual((3, "", 60d), (item.Steps[3].Commands.Count, item.Steps[3].Text, item.Steps[3].DurationMs));
        Assert.IsTrue(Build(Event(1, LiveEventKind.AttemptFinished) with { State = "Passed" }).Steps.All(step => step.State == LiveState.Passed));
        Assert.IsFalse(LiveCaseBuilder.IsComplete([]));
        Assert.IsFalse(LiveCaseBuilder.IsComplete([Started(1, 1)]));
        Assert.IsTrue(LiveCaseBuilder.IsComplete([Event(1, LiveEventKind.AttemptFinished)]));
        Assert.IsFalse(LiveCaseBuilder.IsComplete([Event(2, LiveEventKind.AttemptFinished)]));
    }

    [TestMethod]
    public void EvidenceThatCannotBeTrustedIsNotUsed()
    {
        Assert.IsNull(EvidenceReader.Read(folder.Root, "A-1", null));
        WriteEvidence(1, Outcome.Passed);
        Assert.IsNotNull(EvidenceReader.Read(folder.Root, "a-1", null));
        long[] numbers = [.. EvidenceReader.Read(folder.Root, "A-1", null)!.Value.Select(item => (long)item.Sequence)];
        CollectionAssert.AreEqual(Enumerable.Range(1, 7).Select(number => (long)number).ToArray(), numbers);
        Assert.IsNotNull(EvidenceReader.Read(folder.Root, "A-1", Attempt));
        Assert.IsNull(EvidenceReader.Read(folder.Root, "A-1", Attempt with { Number = 2 }));
        Assert.IsNull(EvidenceReader.Read(folder.Root, "A-2", null));
        folder.Write("steps.jsonl", """{"order":1,"state":"Passed"}""");
        Assert.IsNull(EvidenceReader.Read(folder.Root, "A-1", null)!.Value[^2].Line);
        folder.Write("steps.jsonl", "{");
        Assert.IsNull(EvidenceReader.Read(folder.Root, "A-1", null));
        folder.Write("manifest.json", "{}");
        Assert.IsNull(EvidenceReader.Read(folder.Root, "A-1", null));
        folder.Write("manifest.json", """{"attempt":{"runId":"r"}}""");
        Assert.IsNull(EvidenceReader.Read(folder.Root, "A-1", null));
        folder.Write("steps.jsonl", "");
        folder.Write("manifest.json", """{"attempt":{"runId":"r","caseId":"A-1","number":1},"status":"Passed"}""");
        Assert.AreEqual(2, EvidenceReader.Read(folder.Root, "A-1", null)!.Value.Length);
        File.WriteAllText(folder.PathOf("steps.jsonl"), new string('\n', 16 * 1024 * 1024));
        Assert.AreEqual(2, EvidenceReader.Read(folder.Root, "A-1", null)!.Value.Length);
        using (FileStream large = new(folder.PathOf("steps.jsonl"), FileMode.Create))
        {
            large.SetLength((16 * 1024 * 1024) + 1);
        }

        Assert.IsNull(EvidenceReader.Read(folder.Root, "A-1", null));
    }

    [TestMethod]
    public async Task TheStartOfAStepArrivesFast()
    {
        await using LiveSession session = new("r", [Outline(1)], board);
        PlanRunner runner = new(new Ready(), new RunLimits(), TimeProvider.System) { Observer = EventSender.From(session.PipeName, []) };
        long number = (await board.WaitAsync(0, Token)).Number;
        Command wait = Step(Operation.Fixture, 1) with { Fixture = token => Task.Delay(20, token) };
        List<double> delays = [];
        Task<RunResult> running = runner.ExecuteAsync(new AttemptId("run-1", "A-1", 1), [.. Enumerable.Repeat(wait, 50)], Token);
        int last = 0;
        while (last < 50)
        {
            RunChangesResult news = await board.WaitAsync(number, Token);
            number = news.Number;
            if (news.Live.SingleOrDefault()?.Steps[0].Commands.LastOrDefault() is { } command && command.Order > last)
            {
                last = command.Order;
                delays.Add((DateTime.UtcNow - command.StartedUtc).TotalMilliseconds);
            }
        }

        await running;
        delays.Sort();
        Console.WriteLine($"Step start to board, {delays.Count} steps: median {delays[delays.Count / 2]:0.0} ms, largest {delays[^1]:0.0} ms.");
        Assert.IsLessThan(300, delays[delays.Count / 2]);
    }

    private static LiveCase Build(params LiveEvent[] events) => LiveCaseBuilder.Build("r", Outline(3), events, isOpen: false);

    private static CaseOutline Outline(int steps) => new(
        "A-1", "title", Feature, [.. Enumerable.Range(1, steps).Select(line => new OutlineStep("Given", "sentence " + line, new SourcePosition(Feature, line, 1), null))]);

    private static Command Step(Operation operation, int line) => new(operation, "#Name", "secret", [], new StepOrigin("Given", "secret", Feature, line));

    private static LiveEvent Event(long sequence, LiveEventKind kind) => new() { Attempt = Attempt, Sequence = sequence, Type = kind, Utc = DateTimeOffset.UtcNow };

    private static LiveEvent Started(long sequence, int order) => Event(sequence, LiveEventKind.StepStarted) with
    {
        Order = order, Operation = "Click", Selector = "#Name", Source = "Login.feature", Line = order, State = "Started", LimitMs = 10_000,
    };

    private static LiveEvent Finished(long sequence, int order) =>
        Started(sequence, order) with { Type = LiveEventKind.StepFinished, State = "Passed", DurationMs = 20, LimitMs = null };

    private static LiveEvent Process(long sequence, string phase, int order, string? state, string? cause = null, int? exit = null) =>
        Event(sequence, LiveEventKind.Lifecycle) with { Phase = phase, Order = order, State = state, Cause = cause, ExitCode = exit };

    /// <summary>Writes the two files with the code of the framework, so a change of its format fails here.</summary>
    private void WriteEvidence(int steps, Outcome status)
    {
        EvidenceReport report = new();
        for (int order = 1; order <= steps; order++)
        {
            StepOrigin origin = new("Given", "Click", "Login.feature", order);
            report.Add(new StepRecord(order, DateTimeOffset.UtcNow, Operation.Click, "#Name", origin, 20, status == Outcome.Passed ? "Passed" : "TimeoutException", null));
        }

        LifecycleEvent[] phases =
        [
            new("Before", 1, "Passed", TimeSpan.FromSeconds(1), 5, 0) { FileName = "seed.exe" },
            new("Application", 1, "Started", TimeSpan.FromSeconds(1), 6) { FileName = "app.exe" },
            new("Application", 1, "Exited", TimeSpan.FromSeconds(1), 6, 0) { FileName = "app.exe" },
            new("Cleanup", 1, "Exited", TimeSpan.FromSeconds(1), 7, 0) { FileName = "server.exe" },
        ];
        File.WriteAllBytes(folder.PathOf("steps.jsonl"), report.StepsJsonl());
        File.WriteAllBytes(folder.PathOf("manifest.json"), report.Manifest(new AttemptId("run-1", "A-1", 1), status, null, phases, [], default(VideoState), 0, [], null));
    }

    private async Task<NamedPipeClientStream> ConnectAsync(LiveSession session)
    {
        NamedPipeClientStream pipe = new(".", session.PipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000, Token);
        return pipe;
    }

    private async Task SendAsync(NamedPipeClientStream pipe, params LiveEvent[] events)
    {
        foreach (LiveEvent item in events)
        {
            byte[] line = [.. System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(item, System.Text.Json.JsonSerializerOptions.Web), (byte)'\n'];
            await pipe.WriteAsync(line, Token);
        }
    }

    private async Task<LiveCase> CaseAsync(Func<LiveCase, bool> condition)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        long number = 0;
        while (true)
        {
            RunChangesResult news = await board.WaitAsync(number, limit.Token);
            number = news.Number;
            if (news.Live.LastOrDefault() is { } item && condition(item))
            {
                return item;
            }
        }
    }

    private sealed class Ready : IUiSessionFactory, IUiSession
    {
        public ValueTask<IUiSession> OpenAsync(AttemptId attempt, CancellationToken token) => new(this);

        public ValueTask<Probe> TryAsync(Command command, CancellationToken token) => new(Probe.Complete);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
