using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Evidence;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;
using TalosStep.VisualStudio.Screens;

namespace TalosStep.VisualStudio.Tests;

/// <summary>The evidence window, with a recording whose picture is the number of its frame.</summary>
[TestClass]
public sealed class EvidenceModelTests
{
    /// <summary>The framework records four pictures each second.</summary>
    private const double FrameMs = 250;

    private static readonly SourcePosition StepPlace = new("/p/A.feature", 9, 1);
    private static readonly SourcePosition CodePlace = new("/p/S.cs", 4, 5);

    private readonly CultureInfo language = CultureInfo.CurrentUICulture;
    private readonly CultureInfo numbers = CultureInfo.CurrentCulture;
    private readonly string root = Directory.CreateTempSubdirectory("talosstep-evidence-").FullName;
    private readonly FakeShell shell = new() { Projects = ["/p/P.csproj"] };
    private readonly ScriptedHost code = new();
    private readonly ScriptedHost screen = new();
    private readonly RunCenterTests.Support support = new() { Wanted = false };
    private readonly Dictionary<string, Func<object, object>> answers = [];
    private readonly List<double> frames = [];
    private readonly TaskCompletionSource<object> Never = new();
    private EvidenceModel model = null!;
    private EvidenceAttempt failed = null!;
    private EvidenceAttempt passed = null!;

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    private string Frames => Path.Combine(root, "frames");

    [TestInitialize]
    public void Prepare()
    {
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        HostService host = new(code, new FakeSolutions(new SolutionInfo(Path.Combine(Path.GetTempPath(), "App.sln"), [])));
        RunCenter center = new(host, shell, support, support, new FakeLog());
        model = new EvidenceModel(
            new EvidenceService(new InspectorService(new InspectorHost(screen), host, shell), new FrameStore(Frames, 1000)), shell, center, support);
        failed = Attempt("r2", Step(1, 0), Step(2, 700) with { Operation = "Screenshot" }, Step(3, 1300) with
        {
            State = "TimeoutException", Operation = "Display", Selector = "[redacted]", Expected = "Rejected", LimitMs = 5000, Sentence = "Then it is rejected",
            Position = StepPlace, Definition = CodePlace, Line = 9,
        }) with
        {
            Outcome = "TimedOut", FailedStep = 2, VideoPath = "/e/recording.mp4", VideoState = "Retained", ExampleLine = 12,
        };
        passed = Attempt("r1", Step(1, 0), Step(2, 500), Step(3, 900)) with { VideoPath = "/old/recording.mp4", VideoState = "Retained" };
        answers[ProtocolInfo.ReadEvidenceMethod] = _ => new EvidenceResult(EvidenceStatus.Valid, failed);
        answers[ProtocolInfo.CompareEvidenceMethod] = _ => new EvidenceComparison
        {
            PassedStatus = EvidenceStatus.Valid,
            Passed = passed,
            Pairs =
            [
                new EvidencePair(PairKind.Same, 0, 0) { DifferenceMs = 100 }, new EvidencePair(PairKind.Added, 1, null), new EvidencePair(PairKind.Removed, null, 1),
                new EvidencePair(PairKind.OtherState, 2, 2) { DifferenceMs = -50 },
            ],
            FirstDifference = 1,
        };
        answers[ProtocolInfo.FrameMethod] = request =>
        {
            double offset = ((FrameRequest)request).OffsetMs;
            frames.Add(offset);
            return new FrameResult([(byte)(offset / FrameMs)], 2000);
        };
        answers[ProtocolInfo.DifferenceMethod] = _ => new DifferenceResult([99], 0.25);
        screen.Answer = code.Answer = (method, request, _) => Task.FromResult(answers[method](request));
    }

    [TestCleanup]
    public void Restore()
    {
        model.Dispose();
        (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture) = (language, numbers);
        Directory.Delete(root, recursive: true);
    }

    /// <summary>Acceptance @IDE-009.</summary>
    [TestMethod]
    public async Task TheMomentOfTheFailureIsShownFirst()
    {
        await OpenAsync();

        Assert.AreEqual(1, shell.EvidenceWindows);
        Assert.AreEqual(("2", 1300d, 2000d), (model.Selected, model.Position, model.Length));
        Assert.AreEqual((byte)5, File.ReadAllBytes(model.Image!).Single());
        Assert.AreEqual((byte)3, File.ReadAllBytes(model.PassedImage!).Single());
        Assert.AreEqual(("", ""), (model.Notice, model.PassedNotice));
        foreach (string text in new[]
        {
            "Then it is rejected", "ShouldDisplay [redacted]", "TimeoutException", "limit of 5.0 s", "Expected in the code: Rejected", Strings.EvidenceFoundInPicture, "line 12",
        })
        {
            Assert.Contains(text, model.Details);
        }

        CollectionAssert.AreEqual(
            new[] { "+0.1 s", "First difference: only in this run", "only in the run that passed", "another result, -0.1 s" }, model.Rows.Select(row => row.Difference).ToArray());
        CollectionAssert.AreEqual(new[] { "\u2713", "\u2713", "\u2212", "\u2717" }, model.Rows.Select(row => row.Mark).ToArray());
        Assert.StartsWith("ShouldDisplay [redacted], Then it is rejected, ", model.Rows[3].Name);
        Assert.AreEqual((true, true, false, "A-1  timed out"), (model.HasVideo, model.HasPassed, model.CanKeep, model.Title));
    }

    [TestMethod]
    [DataRow(0, "0")]
    [DataRow(699, "0")]
    [DataRow(700, "1")]
    [DataRow(1299, "1")]
    [DataRow(1950, "2")]
    public async Task TheTimelineSelectsTheStepOfItsMoment(int position, string expected)
    {
        await OpenAsync();

        model.Position = position;
        await model.Showing;

        Assert.AreEqual((expected, (double)position), (model.Selected, model.Position));

        // The number in the picture is the frame of the position. One frame of difference is allowed.
        Assert.IsLessThanOrEqualTo(1, Math.Abs(File.ReadAllBytes(model.Image!).Single() - (int)(position / FrameMs)));

        // A restart shows the same moment again, not the start of the step.
        screen.Connect = _ => new InitializeResult { ProtocolVersion = "1", HostVersion = "1", RuntimeVersion = "10" };
        await RunAsync(model.Restart);
        await model.Showing;
        Assert.IsEmpty(shell.Reported);
        Assert.AreEqual((expected, (double)position), (model.Selected, model.Position));
    }

    [TestMethod]
    public async Task AStepMovesTheTimelineAndAFastChoiceWins()
    {
        await OpenAsync();
        TaskCompletionSource<object> slow = new();
        screen.Answer = (_, _, _) => slow.Task;
        model.Selected = "1";
        Task old = model.Showing;
        screen.Answer = (method, request, _) => Task.FromResult(answers[method](request));
        model.Selected = "0";
        await model.Showing;
        slow.SetResult(new FrameResult([77], 2000));
        await old;

        Assert.AreEqual((0d, (byte)0), (model.Position, File.ReadAllBytes(model.Image!).Single()));

        // An old answer without a picture changes nothing either.
        slow = new();
        screen.Answer = (_, _, _) => slow.Task;
        model.Selected = "1";
        old = model.Showing;
        screen.Answer = (method, request, _) => Task.FromResult(answers[method](request));
        model.Selected = "0";
        await model.Showing;
        slow.SetResult(new FrameResult(null, 0));
        await old;
        Assert.AreEqual((string.Empty, (byte)0), (model.Notice, File.ReadAllBytes(model.Image!).Single()));

        // The pictures of the passed run are read after the ones of this run, so an old answer can also be late there.
        screen.Answer = (method, request, _) => ((FrameRequest)request).VideoPath == "/e/recording.mp4" ? Task.FromResult(answers[method](request)) : Never.Task;
        model.Position = 100;
        await Task.WhenAny(model.Showing, Task.Delay(200, Token));
        old = model.Showing;
        screen.Answer = (method, request, _) => Task.FromResult(answers[method](request));
        model.Selected = "2";
        await model.Showing;
        Never.SetResult(new FrameResult(null, 0));
        await old;
        Assert.AreEqual((byte)3, File.ReadAllBytes(model.PassedImage!).Single());

        // A line that only the passed run has shows only that picture.
        await RunAsync(model.Select, "passed 1");
        await model.Showing;
        Assert.AreEqual((null, (byte)2), (model.Image, File.ReadAllBytes(model.PassedImage!).Single()));
        Assert.Contains("Click", model.Details);
        model.Selected = null!;
        Assert.AreEqual("passed 1", model.Selected);
        model.Selected = "1";
        await model.Showing;
        Assert.AreEqual((null, Strings.EvidenceOnlyHere), (model.PassedImage, model.PassedNotice));
    }

    [TestMethod]
    public async Task WithoutARecordingTheClosestPictureHasANotice()
    {
        failed = failed with { VideoPath = null, VideoState = "Unavailable", Pictures = [Picture("shot-list.png", 2, 800), Picture("failure.png", 3, 800)] };
        answers[ProtocolInfo.CompareEvidenceMethod] = _ => new EvidenceComparison { PassedStatus = EvidenceStatus.Missing };
        await OpenAsync();

        Assert.AreEqual((false, false, true, ""), (model.HasVideo, model.HasPassed, model.CanKeep, model.Notice));
        Assert.AreEqual(Strings.EvidenceNoPassed, model.PassedNotice);
        CollectionAssert.AreEqual(new[] { "shot-list, step 2", "Failure, step 3" }, model.Pictures.Select(item => item.Name).ToArray());
        Assert.IsTrue(model.Pictures.All(item => item.Path.StartsWith(Frames, StringComparison.Ordinal)));
        model.Selected = "0";
        await model.Showing;
        Assert.Contains("closest picture: shot-list, step 2", model.Notice);
        model.Position = 5;
        Assert.AreEqual("0", model.Selected);

        await RunAsync(model.KeepVideos);
        Assert.AreEqual((true, false, Strings.EvidenceKept), (support.KeepsVideos, model.CanKeep, shell.Told.Single()));
        Assert.IsTrue(model.Rows.All(row => row.Difference.Length == 0));
    }

    [TestMethod]
    public async Task WithoutAnyPictureTheStepsStay()
    {
        failed = Attempt("r2", Step(1, null)) with { Pictures = [Picture("gone.png", 1, 1) with { Path = "/none/gone.png" }] };
        passed = Attempt("r1", Step(1, null));
        answers[ProtocolInfo.CompareEvidenceMethod] = _ => new EvidenceComparison
        {
            PassedStatus = EvidenceStatus.Valid, Passed = passed, Pairs = [new EvidencePair(PairKind.Same, 0, 0) { DifferenceMs = 0 }],
        };
        await OpenAsync();

        Assert.AreEqual((null, Strings.EvidenceNoPicture, Strings.EvidencePassedNoPicture), (model.Image, model.Notice, model.PassedNotice));
        Assert.IsEmpty(model.Pictures);
        model.IsMarking = true;
        await model.Showing;
        Assert.AreEqual(Strings.EvidenceNoDifferencePicture, model.DifferenceNotice);
        await RunAsync(model.Enlarge);
        await RunAsync(model.Enlarge, "passed");
        await RunAsync(model.Enlarge, "other.png");
        await RunAsync(model.OpenPlayer);
        await RunAsync(model.GoToStep);
        Assert.IsEmpty(shell.Pictures);
        Assert.IsEmpty(shell.Opened);
        Assert.AreEqual(Strings.EvidenceNoPlace, shell.Told.Single());
    }

    [TestMethod]
    [DataRow(EvidenceStatus.Missing)]
    [DataRow(EvidenceStatus.Interrupted)]
    [DataRow(EvidenceStatus.Corrupt)]
    [DataRow(EvidenceStatus.Newer)]
    [DataRow(EvidenceStatus.OtherCase)]
    public async Task EvidenceThatCannotBeReadSaysWhy(EvidenceStatus status)
    {
        await OpenAsync();
        answers[ProtocolInfo.ReadEvidenceMethod] = _ => new EvidenceResult(status, null);
        await OpenAsync();

        Assert.AreEqual((false, "", 0, null), (model.HasAttempt, model.Title, model.Rows.Count, model.Image));
        Assert.AreEqual((false, false), (model.HasPassed, model.CanKeep));
        Assert.AreEqual(EvidenceTexts.Explain(status), model.Message);
        await RunAsync(model.CopySummary);
        await RunAsync(model.ShowFolder);
        await RunAsync(model.OpenPlayer);
        await RunAsync(model.GoToStep);
        await RunAsync(model.Select, "0");
        await RunAsync(model.Select);
        model.Position = 3;
        Assert.AreEqual((0, 0), (shell.Copied.Count, shell.Opened.Count));
    }

    [TestMethod]
    public async Task TheTimelineHasTheLengthOfThisRun()
    {
        answers[ProtocolInfo.FrameMethod] = request =>
        {
            frames.Add(((FrameRequest)request).OffsetMs);
            return new FrameResult([1], ((FrameRequest)request).VideoPath == "/e/recording.mp4" ? 2000 : 9000);
        };
        await OpenAsync();
        Assert.AreEqual(2000d, model.Length);

        // Positions that are close show the same picture, so it is read once.
        int read = frames.Count;
        model.Position = 1310;
        await model.Showing;
        Assert.HasCount(read, frames);
    }

    [TestMethod]
    [DataRow("/e/recording.mp4")]
    [DataRow("/old/recording.mp4")]
    public async Task AnOldAnswerWithoutAPictureChangesNothing(string late)
    {
        await OpenAsync();
        TaskCompletionSource<object> slow = new();
        TaskCompletionSource asked = new();
        screen.Answer = (method, request, _) =>
        {
            if (((FrameRequest)request).VideoPath != late)
            {
                return Task.FromResult(answers[method](request));
            }

            asked.SetResult();
            return slow.Task;
        };
        model.Selected = "0";
        Task old = model.Showing;
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        screen.Answer = (method, request, _) => Task.FromResult(answers[method](request));
        model.Selected = "2";
        await model.Showing;
        slow.SetResult(new FrameResult(null, 0));
        await old;

        Assert.AreEqual((string.Empty, string.Empty), (model.Notice, model.PassedNotice));
        Assert.IsNotNull(model.Image);
        Assert.IsNotNull(model.PassedImage);
    }

    [TestMethod]
    public async Task TheTimelineChoosesTheStepAndStaysAfterARestart()
    {
        await OpenAsync();
        await RunAsync(model.Select, "2");
        await model.Showing;
        string last = model.Details;
        await RunAsync(model.Select, "0");
        await model.Showing;
        Assert.AreNotEqual(last, model.Details);

        model.Position = 1400;
        await model.Showing;
        Assert.AreEqual(("2", last), (model.Selected, model.Details));
        await RunAsync(model.Restart);
        Assert.AreEqual(1400, model.Position);
        model.IsMarking = true;
        await model.Showing;
        Assert.AreEqual(1400, model.Position);
    }

    [TestMethod]
    public void TheLastStepEndsTheTimeline() => Assert.AreEqual(850, EvidenceTimeline.LengthOf([Step(1, 700), Step(2, null)]));

    [TestMethod]
    public async Task AnOldComparisonDoesNotReplaceANewOne()
    {
        await OpenAsync();
        TaskCompletionSource<object> slow = new();
        screen.Answer = (method, request, _) => method == ProtocolInfo.DifferenceMethod ? slow.Task : Task.FromResult(answers[method](request));
        model.IsMarking = true;
        await Task.WhenAny(model.Showing, Task.Delay(200, Token));
        Task old = model.Showing;
        screen.Answer = (method, request, _) => Task.FromResult(answers[method](request));
        model.Selected = "0";
        await model.Showing;
        slow.SetResult(new DifferenceResult(null, 0));
        await old;

        Assert.StartsWith("25.0", model.DifferenceNotice);
    }

    [TestMethod]
    public async Task AnInspectorThatFailsLeavesTheStepsAndTheCaptures()
    {
        failed = failed with { Pictures = [Picture("failure.png", 3, 800)] };
        screen.Answer = (_, _, _) => throw new HostUnavailableException(HostFailure.RestartLimitReached, "x");
        int restarts = 0;
        screen.Connect = isRestart =>
        {
            restarts += isRestart ? 1 : 0;
            return new InitializeResult { ProtocolVersion = "1", HostVersion = "1", RuntimeVersion = "10" };
        };
        await OpenAsync();

        Assert.AreEqual((Strings.ScreenStopped, true), (model.Notice, model.CanRestart));
        Assert.IsNotNull(model.Image);
        screen.Answer = (_, _, _) => throw new HostUnavailableException(HostFailure.Rejected, "x");
        model.Selected = "0";
        await model.Showing;
        Assert.StartsWith(Strings.EvidenceVideoUnreadable + " This is not the moment", model.Notice);
        Assert.IsFalse(model.CanRestart);
        answers[ProtocolInfo.FrameMethod] = _ => new FrameResult(null, 0);
        screen.Answer = (method, request, _) => Task.FromResult(answers[method](request));
        model.Selected = "2";
        await model.Showing;
        Assert.AreEqual((Strings.EvidenceVideoUnreadable, false), (model.Notice, model.CanRestart));
        Assert.IsEmpty(shell.Reported);
        await RunAsync(model.Restart);
        Assert.AreEqual((1, Strings.EvidenceVideoUnreadable), (restarts, model.Notice));

        // Anything that is not expected is reported once and closes nothing.
        screen.Answer = (_, _, _) => throw new InvalidOperationException();
        model.Selected = "0";
        await model.Showing;
        Assert.HasCount(1, shell.Reported);
    }

    [TestMethod]
    public async Task TheDifferencesAreMarkedOnlyBetweenEqualSizes()
    {
        await OpenAsync();
        model.IsMarking = true;
        await model.Showing;
        Assert.AreEqual((byte)99, File.ReadAllBytes(model.Image!).Single());
        Assert.StartsWith("25.0", model.DifferenceNotice);

        answers[ProtocolInfo.DifferenceMethod] = _ => new DifferenceResult(null, 0);
        model.Selected = "0";
        await model.Showing;
        Assert.AreEqual(Strings.EvidenceOtherPictures, model.DifferenceNotice);
        answers[ProtocolInfo.DifferenceMethod] = _ => throw new HostUnavailableException(HostFailure.Rejected, "x");
        model.Selected = "2";
        await model.Showing;
        Assert.AreEqual((Strings.EvidenceVideoUnreadable, false), (model.DifferenceNotice, model.CanRestart));
        answers[ProtocolInfo.DifferenceMethod] = _ => throw new HostUnavailableException(HostFailure.RestartLimitReached, "x");
        model.Selected = "0";
        await model.Showing;
        Assert.AreEqual((Strings.ScreenStopped, true), (model.DifferenceNotice, model.CanRestart));

        failed = failed with { Pictures = [Picture("failure.png", 3, 800)] };
        passed = passed with { Pictures = [Picture("shot-a.png", 1, 640)] };
        await OpenAsync();
        Assert.StartsWith("The window had another size: 800 x 600 now and 640 x 600", model.DifferenceNotice);

        // Two pictures are necessary, and here only one run has them.
        passed = passed with { VideoPath = null, Pictures = [] };
        await OpenAsync();
        Assert.IsNotNull(model.Image);
        Assert.AreEqual(Strings.EvidenceNoDifferencePicture, model.DifferenceNotice);
        model.IsMarking = false;
        await model.Showing;
        Assert.AreEqual("", model.DifferenceNotice);
    }

    [TestMethod]
    public async Task TheActionsUseTheChosenStep()
    {
        answers[ProtocolInfo.StartRunMethod] = _ => new RunInfo { Id = "r", ProjectFile = "/p/P.csproj", CaseIds = ["A-1"], State = RunState.Finished };
        answers[ProtocolInfo.RunChangesMethod] = _ => new RunChangesResult { Number = 1, Runs = [], OpenRuns = [], Output = [], Live = [] };
        failed = failed with { Pictures = [Picture("shot.png", 2, 800)] };
        await OpenAsync();

        await RunAsync(model.GoToStep);
        await RunAsync(model.GoToDefinition);
        await RunAsync(model.ShowFolder);
        await RunAsync(model.OpenPlayer);
        CollectionAssert.AreEqual(new[] { "/p/A.feature:9:1", "/p/S.cs:4:5", failed.Folder, "/e/recording.mp4" }, shell.Opened);
        await RunAsync(model.CopySummary);
        string summary = shell.Copied.Single();
        Assert.AreEqual(string.Join(Environment.NewLine, "A-1: timed out", "Step 3 (Display): TimeoutException, 0.2 s", "A.feature:9"), summary);
        await RunAsync(model.Enlarge);
        await RunAsync(model.Enlarge, "passed");
        CollectionAssert.AreEqual(new byte[] { 5, 3 }, shell.Pictures.Select(item => item.Png.Single()).ToArray());
        await RunAsync(model.Enlarge, "shot.png");
        Assert.AreEqual(("shot, step 2", (byte)102), (shell.Pictures[2].Description, shell.Pictures[2].Png.Single()));

        // This step is only in the run that passed, and it has no place.
        model.Selected = model.Rows[2].Key;
        await model.Showing;
        await RunAsync(model.GoToStep);
        Assert.AreEqual(Strings.EvidenceNoPlace, shell.Told.Single());
        model.Selected = "none";
        await RunAsync(model.GoToStep);
        Assert.AreEqual((1, ""), (shell.Told.Count, model.Details));

        await RunAsync(model.RunAgain);
        RunRequest run = (RunRequest)code.Requests.Single(item => item.Method == ProtocolInfo.StartRunMethod).Request;
        Assert.AreEqual(("/p/P.csproj", "A-1", false), (run.ProjectFile, run.CaseIds.Single(), run.KeepsVideo));
    }

    [TestMethod]
    public async Task AFolderOfAnotherComputerCanBeOpened()
    {
        await RunAsync(model.OpenFolder);
        Assert.IsFalse(model.HasAttempt);
        shell.Folder = "/download/attempt-01";
        await RunAsync(model.OpenFolder);
        Assert.AreEqual(new EvidenceRequest("/download/attempt-01", null, "/p/P.csproj"), code.Requests.First().Request);
        Assert.IsTrue(model.HasAttempt);
        Assert.IsEmpty(shell.Asked);

        shell.Projects = ["/p/P.csproj", "/q/Q.csproj"];
        shell.Choice = 1;
        await RunAsync(model.OpenFolder);
        Assert.AreEqual("/q/Q.csproj", ((EvidenceRequest)code.Requests.Last(item => item.Method == ProtocolInfo.ReadEvidenceMethod).Request).ProjectFile);
        shell.Projects = [];
        await RunAsync(model.OpenFolder);
        await RunAsync(model.RunAgain);
        Assert.AreEqual(Strings.EvidenceNoProject, shell.Told.Single());
        await RunAsync(model.ListClean);
        Assert.AreEqual((Strings.EvidenceNoProject, false), (model.Message, model.IsCleaning));
    }

    [TestMethod]
    public async Task OnlyWhatTheUserConfirmsIsDeleted()
    {
        EvidenceItem[] items = [Item("a", 2048), Item("b", 3 * 1024 * 1024)];
        answers[ProtocolInfo.ListEvidenceMethod] = _ => new EvidenceList(items);
        answers[ProtocolInfo.DeleteEvidenceMethod] = _ => new DeleteEvidenceResult(1, 1);
        await RunAsync(model.ListClean);
        Assert.AreEqual((true, "2 attempts, 3 MB"), (model.IsCleaning, model.CleanTotal));
        Assert.Contains("2 KB", model.CleanRows[0].Text);

        await RunAsync(model.DeleteChosen);
        await RunAsync(model.ChooseAll);
        await RunAsync(model.DeleteChosen);
        Assert.IsFalse(code.Requests.Any(item => item.Method == ProtocolInfo.DeleteEvidenceMethod));
        await RunAsync(model.ChooseAll);
        Assert.IsFalse(model.CleanRows.Any(item => item.IsChosen));
        model.CleanRows[1].IsChosen = true;
        shell.Answer = true;
        await RunAsync(model.DeleteChosen);
        DeleteEvidenceRequest request = (DeleteEvidenceRequest)code.Requests.Single(item => item.Method == ProtocolInfo.DeleteEvidenceMethod).Request;
        Assert.AreEqual("/e/b", request.Folders.Single());
        Assert.StartsWith("1 folders were not deleted", shell.Told.Single());
        await RunAsync(model.CloseClean);
        Assert.AreEqual((false, 0), (model.IsCleaning, model.CleanRows.Count));

        // Nothing is told when every folder was deleted.
        answers[ProtocolInfo.DeleteEvidenceMethod] = _ => new DeleteEvidenceResult(2, 0);
        await RunAsync(model.ListClean);
        await RunAsync(model.ChooseAll);
        await RunAsync(model.DeleteChosen);
        Assert.HasCount(1, shell.Told);

        static EvidenceItem Item(string name, long bytes) => new("/e/" + name, "r", name, 1, "Cancelled", DateTime.UtcNow, bytes);
    }

    [TestMethod]
    public async Task ClosingTheWindowDeletesTheCopies()
    {
        failed = failed with { Pictures = [Picture("failure.png", 3, 800)] };
        byte[] original = File.ReadAllBytes(failed.Pictures[0].Path);
        await model.ResumeAsync(Token);
        await OpenAsync();
        Assert.IsNotEmpty(Directory.GetFiles(Frames, "*.png", SearchOption.AllDirectories));

        model.Hide();
        Assert.IsEmpty(Directory.GetDirectories(Frames));
        Assert.IsNull(model.Image);
        await model.ResumeAsync(Token);
        Assert.IsNotNull(model.Image);
        Assert.HasCount(1, model.Pictures);
        await model.ResumeAsync(Token);
        Assert.HasCount(1, model.Pictures);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(failed.Pictures[0].Path));
    }

    [TestMethod]
    public async Task TheCopiesHaveALimitAndOldOnesGoAway()
    {
        string stale = Path.Combine(Frames, "stale");
        Directory.CreateDirectory(stale);
        await File.WriteAllTextAsync(Path.Combine(stale, "in-use"), "", Token);
        using FrameStore store = new(Frames, 10);
        string first = await store.AddAsync("a", new byte[6], Token);
        string second = await store.AddAsync("b", new byte[4], Token);
        Assert.AreEqual(first, store.Find("a"));
        string third = await store.AddAsync("c", new byte[4], Token);
        string large = await store.AddAsync("d", new byte[50], Token);

        Assert.IsFalse(Directory.Exists(stale));
        Assert.IsNull(store.Find("b"));
        Assert.IsFalse(File.Exists(first) || File.Exists(second) || File.Exists(third));
        Assert.AreEqual(large, store.Find("d"));

        // A second window has its own folder and leaves this one alone where the system has file locks.
        using FrameStore other = new(Frames, 10);
        string path = await other.AddAsync("a", [1], Token);
        Assert.AreNotEqual(Path.GetDirectoryName(large), Path.GetDirectoryName(path));
        store.Clear();
        store.Clear();
    }

    [TestMethod]
    public async Task AnAttemptWithoutStepsIsExplained()
    {
        failed = Attempt("r2");
        passed = Attempt("r1");
        answers[ProtocolInfo.CompareEvidenceMethod] = _ => new EvidenceComparison { PassedStatus = EvidenceStatus.Valid, Passed = passed, Pairs = [] };
        await OpenAsync();

        Assert.AreEqual((Strings.EvidenceNoSteps, 0d, 0, ""), (model.Message, model.Length, model.Rows.Count, model.Details));
        await RunAsync(model.GoToStep);
        Assert.IsEmpty(shell.Told);

        // The folder that the user chose had no attempt, so no case is known.
        answers[ProtocolInfo.ReadEvidenceMethod] = _ => new EvidenceResult(EvidenceStatus.Missing, null);
        shell.Folder = "/none";
        await RunAsync(model.OpenFolder);
        await RunAsync(model.RunAgain);
        Assert.AreEqual(Strings.EvidenceNoProject, shell.Told.Single());
    }

    [TestMethod]
    [DataRow(800, 600, 800, 600, false)]
    [DataRow(800, 600, 640, 600, true)]
    [DataRow(800, 600, 800, 480, true)]
    [DataRow(0, 0, 800, 600, false)]
    [DataRow(800, 600, 0, 0, false)]
    public void OnlyPicturesTellTheSizeOfTheWindow(int width, int height, int otherWidth, int otherHeight, bool expected)
    {
        Assert.AreEqual(expected, EvidenceTimeline.OtherSize(Of(width, height), Of(otherWidth, otherHeight)) is not null);

        EvidenceAttempt Of(int wide, int high) => passed with { Pictures = wide == 0 ? [] : [new EvidencePicture("a.png", "/a.png", null, wide, high)] };
    }

    [TestMethod]
    public async Task AFolderThatCannotBeDeletedStays()
    {
        string kept = Path.Combine(Frames, "kept");
        Directory.CreateDirectory(Path.Combine(kept, "in-use"));
        using FrameStore store = new(Frames, 10);
        await store.AddAsync("a", [1], Token);

        Assert.IsTrue(Directory.Exists(kept));
        Assert.AreEqual("a", new PictureRow(new EvidencePicture("a.png", "/a.png", null, 1, 1), "/a.png").Name);
    }

    [TestMethod]
    public void TheFactsNameEveryProblem()
    {
        string facts = EvidenceTexts.Facts(failed with
        {
            Version = "2.1", Revision = "0123456789", HasFeatureChanged = true, DroppedFrames = 4, Warnings = ["Slow disk."], DateUtc = DateTime.UnixEpoch,
            Problems = [new EvidenceFault("../x", EvidenceFaultKind.Refused), new EvidenceFault("a.png", EvidenceFaultKind.Missing), new EvidenceFault("b.png", EvidenceFaultKind.Damaged)],
        });

        foreach (string text in new[] { "2.1", "0123456789", Strings.EvidenceFeatureChanged, "4", "Slow disk.", "../x was refused", "a.png is missing", "b.png is damaged", Strings.Get("VideoRetained") })
        {
            Assert.Contains(text, facts);
        }

        Assert.AreEqual("", EvidenceTexts.Facts(passed with { VideoState = "Unknown" }));
        Assert.Contains("1", EvidenceTexts.Facts(passed with { VideoState = "Unknown", DroppedFrames = 1 }));
        CollectionAssert.AreEqual(new[] { "2 KB", "1 MB", "3 MB" }, new long[] { 2048, 1 << 20, 3 << 20 }.Select(EvidenceTexts.Size).ToArray());
        Assert.AreEqual("A-1: passed", EvidenceTexts.Summary(passed, null));
        CollectionAssert.AreEqual(
            new[] { "passed", "cancelled", "failed" }, new[] { "Passed", "Cancelled", "Failed" }.Select(EvidenceTexts.Outcome).ToArray());
        Assert.AreEqual(Strings.EvidencePassedUnreadable, EvidenceTexts.Passed(new EvidenceComparison { PassedStatus = EvidenceStatus.Corrupt }));
    }

    [TestMethod]
    [DataRow(-150, "-0.2 s")]
    [DataRow(0, "+0.0 s")]
    [DataRow(150, "+0.2 s")]
    public void TheDifferenceHasASign(double milliseconds, string expected) =>
        Assert.AreEqual(expected, EvidenceTexts.Difference(new EvidencePair(PairKind.Same, 0, 0) { DifferenceMs = milliseconds }));

    [TestMethod]
    public void TheNameOfARowHasNoEmptyParts() => Assert.AreEqual(
        "Click #Save, passed, 0.2 s", new EvidenceRow(Step(1, null), new EvidencePair(PairKind.Same, 0, 0), isFirstDifference: false, hasComparison: false).Name);

    private static EvidenceStep Step(int order, double? offset) => new()
    {
        Order = order, Operation = "Click", Selector = "#Save", Source = "A.feature", Line = order, DurationMs = 150, State = "Passed", OffsetMs = offset,
    };

    private EvidenceAttempt Attempt(string run, params EvidenceStep[] steps) =>
        new() { Folder = Path.Combine(root, run), RunId = run, CaseId = "A-1", Attempt = 1, Outcome = "Passed", Steps = steps };

    private EvidencePicture Picture(string name, int order, int width)
    {
        string path = Path.Combine(root, name);
        File.WriteAllBytes(path, [(byte)(100 + order)]);
        return new EvidencePicture(name, path, order, width, 600);
    }

    private Task OpenAsync() => model.OpenAsync(new EvidenceRequest(failed.Folder, "A-1", "/p/P.csproj"), Token);

    private Task RunAsync(AsyncCommand command, object? parameter = null) => ((IAsyncCommand)command).ExecuteAsync(parameter, null!, Token);
}
