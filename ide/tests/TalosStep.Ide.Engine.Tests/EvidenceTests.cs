using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Core;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Evidence;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Evidence as data that can be incomplete, damaged or hostile.</summary>
[TestClass]
public sealed class EvidenceTests : IDisposable
{
    private const string Good = """{"attempt":{"runId":"r","caseId":"A-1","number":1},"status":"Failed","files":[FILES]}""";
    private readonly TestFolder folder = new();
    private readonly EvidenceFolderReader reader = new();

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    public void Dispose() => folder.Dispose();

    [TestMethod]
    public void ACompleteAttemptIsReadAndNothingChanges()
    {
        string path = EvidenceFolder.Write(
            folder.Root, "r", "A-1", Outcome.TimedOut,
            [
                EvidenceFolder.Step(1, 3, offset: 0), EvidenceFolder.Step(2, 4, Operation.Screenshot, offset: 40, selector: "after"),
                EvidenceFolder.Step(3, 5, Operation.Display, "TimeoutException", 80), EvidenceFolder.Step(4, 6, Operation.Click, "Passed"),
            ],
            ["shot-after.png", "failure.png", "recording.mp4"], VideoState.Retained);
        string before = EvidenceFolder.Snapshot(path);

        EvidenceResult result = reader.Read(path, "a-1");

        EvidenceAttempt attempt = result.Attempt!;
        Assert.AreEqual(EvidenceStatus.Valid, result.Status);
        Assert.AreEqual(("r", "A-1", 1, "TimedOut", "TimeoutException", "2.1"), (attempt.RunId, attempt.CaseId, attempt.Attempt, attempt.Outcome, attempt.Failure, attempt.Version));
        Assert.AreEqual((2, 3, "Retained", "One warning."), (attempt.FailedStep, attempt.DroppedFrames, attempt.VideoState, attempt.Warnings.Single()));
        Assert.AreEqual(Path.Combine(path, "recording.mp4"), attempt.VideoPath);
        CollectionAssert.AreEqual(new int?[] { 2, 3 }, attempt.Pictures.Select(picture => picture.Order).ToArray());
        Assert.AreEqual((800, 600), (attempt.Pictures[0].Width, attempt.Pictures[0].Height));
        CollectionAssert.AreEqual(new double?[] { 0, 40, 80, null }, attempt.Steps.Select(step => step.OffsetMs).ToArray());
        Assert.AreEqual(("Click", "#Save", "A.feature", 3, 20d), (attempt.Steps[0].Operation, attempt.Steps[0].Selector, attempt.Steps[0].Source, attempt.Steps[0].Line, attempt.Steps[0].DurationMs));
        Assert.IsEmpty(attempt.Problems);
        Assert.AreEqual(before, EvidenceFolder.Snapshot(path));
    }

    [TestMethod]
    public void AnAttemptWithoutVideoPicturesOrStepsIsStillValid()
    {
        EvidenceAttempt empty = reader.Read(EvidenceFolder.Write(folder.Root, "r", "A-1", Outcome.Failed, [], ["failure.png"]), null).Attempt!;
        Assert.AreEqual((null, null, null), (empty.VideoPath, empty.FailedStep, empty.Pictures.Single().Order));

        // An attempt can fail after its last command, and a picture without its own line stays without a step.
        EvidenceAttempt late = reader.Read(
            EvidenceFolder.Write(folder.Root, "r", "A-2", Outcome.Failed, [EvidenceFolder.Step(1, 3)], ["failure.png", "shot-x.png"]), null).Attempt!;
        CollectionAssert.AreEqual(new int?[] { 1, null }, late.Pictures.Select(picture => picture.Order).ToArray());
    }

    [TestMethod]
    [DataRow(null, EvidenceStatus.Interrupted)]
    [DataRow("", EvidenceStatus.Corrupt)]
    [DataRow("{", EvidenceStatus.Corrupt)]
    [DataRow("null", EvidenceStatus.Corrupt)]
    [DataRow("{}", EvidenceStatus.Corrupt)]
    [DataRow("""{"attempt":{"runId":"r"},"status":"Passed"}""", EvidenceStatus.Corrupt)]
    [DataRow("""{"attempt":{"caseId":"A-1"},"status":"Passed"}""", EvidenceStatus.Corrupt)]
    [DataRow("""{"attempt":{"runId":"r","caseId":"A-1"}}""", EvidenceStatus.Corrupt)]
    [DataRow("""{"attempt":{"runId":"r","caseId":"B-1"},"status":"Passed"}""", EvidenceStatus.OtherCase)]
    [DataRow("""{"attempt":{"runId":"r","caseId":"A-1"},"status":"Paused"}""", EvidenceStatus.Newer)]
    [DataRow("""{"attempt":{"runId":"r","caseId":"A-1"},"status":"Passed","video":{"state":"Cloud"}}""", EvidenceStatus.Newer)]
    [DataRow("""{"attempt":{"runId":"r","caseId":"A-1"},"status":"Passed","video":{}}""", EvidenceStatus.Valid)]
    [DataRow("""{"attempt":{"runId":"r","caseId":"A-1"},"status":"Passed","future":1}""", EvidenceStatus.Valid)]
    public void AManifestThatCannotBeUsedSaysWhy(string? text, EvidenceStatus expected)
    {
        folder.Write("steps.jsonl", "");
        if (text is not null)
        {
            folder.Write("manifest.json", text);
        }

        EvidenceResult result = reader.Read(folder.Root, "A-1");

        Assert.AreEqual(expected, result.Status);
        Assert.AreEqual(expected == EvidenceStatus.Valid, result.Attempt is not null);
    }

    [TestMethod]
    public void AFolderThatIsGoneIsMissing()
    {
        Assert.AreEqual(EvidenceStatus.Missing, reader.Read(folder.Root, null).Status);
        Assert.AreEqual(EvidenceStatus.Missing, reader.Read(folder.PathOf("none"), null).Status);
        Assert.AreEqual(EvidenceStatus.Missing, reader.Read("relative", null).Status);
    }

    [TestMethod]
    [DataRow("../secret.png")]
    [DataRow("..")]
    [DataRow("/etc/passwd")]
    [DataRow("C:\\\\x.png")]
    [DataRow("a\\\\b.png")]
    [DataRow("x.png:stream")]
    [DataRow(" ")]
    [DataRow("x.png.")]
    public void ANameThatLeavesTheFolderIsRefused(string name)
    {
        File.WriteAllBytes(folder.PathOf("secret.png"), EvidenceFolder.Png(1, 1));
        folder.Write("a/manifest.json", Good.Replace("FILES", $"\"{name}\",null", StringComparison.Ordinal));

        EvidenceAttempt attempt = reader.Read(folder.PathOf("a"), "A-1").Attempt!;

        Assert.IsEmpty(attempt.Pictures);
        CollectionAssert.AreEqual(new[] { EvidenceFaultKind.Refused, EvidenceFaultKind.Refused }, attempt.Problems.Select(problem => problem.Kind).ToArray());
    }

    [TestMethod]
    public void ALinkIsRefused()
    {
        File.WriteAllBytes(folder.PathOf("secret.png"), EvidenceFolder.Png(1, 1));
        folder.Write("a/manifest.json", Good.Replace("FILES", "\"failure.png\"", StringComparison.Ordinal));
        folder.Write("b/x", "");
        try
        {
            File.CreateSymbolicLink(folder.PathOf("a/failure.png"), folder.PathOf("secret.png"));
            File.CreateSymbolicLink(folder.PathOf("b/manifest.json"), folder.PathOf("a/manifest.json"));
        }
        catch (Exception exception) when (OperatingSystem.IsWindows() && exception is IOException or UnauthorizedAccessException)
        {
            Assert.Inconclusive("This Windows account cannot create links.");
        }

        Assert.AreEqual(new EvidenceFault("failure.png", EvidenceFaultKind.Refused), reader.Read(folder.PathOf("a"), "A-1").Attempt!.Problems.Single());
        Assert.AreEqual(EvidenceStatus.Corrupt, reader.Read(folder.PathOf("b"), "A-1").Status);
    }

    [TestMethod]
    public void DamagedAndMissingFilesAreListed()
    {
        folder.Write("manifest.json", Good.Replace(
            "FILES", "\"gone.png\",\"text.png\",\"short.png\",\"wide.png\",\"tall.png\",\"flat.png\",\"zero.png\",\"notes.txt\",\"recording.mp4\",\"steps.jsonl\"", StringComparison.Ordinal));
        folder.Write("text.png", new string('x', 100));
        folder.Write("short.png", "x");
        File.WriteAllBytes(folder.PathOf("wide.png"), EvidenceFolder.Png(20_000, 10));
        File.WriteAllBytes(folder.PathOf("tall.png"), EvidenceFolder.Png(10, 20_000));
        File.WriteAllBytes(folder.PathOf("flat.png"), EvidenceFolder.Png(10, 0));
        File.WriteAllBytes(folder.PathOf("zero.png"), EvidenceFolder.Png(0, 10));
        folder.Write("notes.txt", "x");
        folder.Write("recording.mp4", new string('x', 100));
        folder.Write("steps.jsonl", "{\"order\":1,\"videoOffsetMs\":-5}\n{\"order\":2,\"origin\":{}}\n{\"order\":");

        EvidenceAttempt attempt = reader.Read(folder.Root, "A-1").Attempt!;

        Assert.AreEqual(EvidenceFaultKind.Missing, attempt.Problems[0].Kind);
        Assert.IsTrue(attempt.Problems.Skip(1).All(problem => problem.Kind == EvidenceFaultKind.Damaged));
        Assert.HasCount(10, attempt.Problems);
        Assert.IsNull(attempt.VideoPath);

        // The lines before the damaged one are good.
        Assert.HasCount(2, attempt.Steps);
        Assert.AreEqual((null, null, 0), (attempt.Steps[0].OffsetMs, attempt.Steps[0].Source, attempt.FailedStep));
        folder.Write("steps.jsonl", "null");
        Assert.IsEmpty(reader.Read(folder.Root, "A-1").Attempt!.Steps);
        folder.Write("recording.mp4", "x");
        Assert.IsNull(reader.Read(folder.Root, "A-1").Attempt!.VideoPath);
    }

    [TestMethod]
    public void FilesThatAreTooLargeAreNotRead()
    {
        folder.Write("manifest.json", Good.Replace("FILES", "\"steps.jsonl\",\"failure.png\"", StringComparison.Ordinal));
        folder.Write("steps.jsonl", string.Concat(Enumerable.Repeat("{\"order\":1}\n", 3001)));
        File.WriteAllBytes(folder.PathOf("failure.png"), EvidenceFolder.Png(1, 1));
        Grow("failure.png", (64L * 1024 * 1024) + 1);

        EvidenceAttempt attempt = reader.Read(folder.Root, "A-1").Attempt!;
        Assert.HasCount(3000, attempt.Steps);
        CollectionAssert.AreEqual(new[] { "steps.jsonl", "failure.png" }, attempt.Problems.Select(problem => problem.File).ToArray());

        Grow("failure.png", 64L * 1024 * 1024);
        Assert.AreEqual("steps.jsonl", reader.Read(folder.Root, "A-1").Attempt!.Problems.Single().File);

        // A file of exactly the largest size is still read. Spaces around the values mean nothing.
        Fill("manifest.json", 16 * 1024 * 1024);
        Assert.HasCount(3000, reader.Read(folder.Root, "A-1").Attempt!.Steps);

        Grow("steps.jsonl", (16 * 1024 * 1024) + 1);
        Assert.IsEmpty(reader.Read(folder.Root, "A-1").Attempt!.Steps);
        Grow("manifest.json", (16 * 1024 * 1024) + 1);
        Assert.AreEqual(EvidenceStatus.Corrupt, reader.Read(folder.Root, "A-1").Status);
    }

    /// <summary>On these systems, the empty part of a file needs no disk.</summary>
    [TestMethod]
    [OSCondition(ConditionMode.Exclude, OperatingSystems.Windows)]
    public void ARecordingHasALimitToo()
    {
        folder.Write("manifest.json", Good.Replace("FILES", "\"recording.mp4\"", StringComparison.Ordinal));
        File.WriteAllBytes(folder.PathOf("recording.mp4"), EvidenceFolder.Video);
        Grow("recording.mp4", 1L << 31);
        Assert.IsNotNull(reader.Read(folder.Root, "A-1").Attempt!.VideoPath);

        Grow("recording.mp4", (1L << 31) + 1);
        Assert.IsNull(reader.Read(folder.Root, "A-1").Attempt!.VideoPath);
    }

    [TestMethod]
    public void AnotherProgramCanDeleteTheFilesAtAnyTime()
    {
        string path = EvidenceFolder.Write(folder.Root, "r", "A-1", Outcome.Passed, [EvidenceFolder.Step(1, 1)], ["recording.mp4"], VideoState.Retained);
        Assert.IsNotNull(reader.Read(path, null).Attempt);
        using (new FileStream(Path.Combine(path, "steps.jsonl"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            Assert.HasCount(1, reader.Read(path, null).Attempt!.Steps);
        }

        Directory.Delete(path, recursive: true);
        Assert.AreEqual(EvidenceStatus.Missing, reader.Read(path, null).Status);
    }

    [TestMethod]
    [DataRow("1 2 3", "1 2 3", "", null)]
    [DataRow("1 9 2 3", "1 2 3", "+9", 1)]
    [DataRow("1 3", "1 2 3", "-2", 1)]
    [DataRow("1 2 2 3", "1 2 3", "+2", 2)]
    [DataRow("1 2 3", "1 2 2 3", "-2", 2)]
    [DataRow("9 2", "1 2", "+9 -1", 0)]
    [DataRow("1 2 3!", "1 2 3", "!3", 2)]
    [DataRow("1 2!", "1 2 3 4", "!2 -3 -4", 1)]
    [DataRow("1", "2 1", "-2", 0)]
    [DataRow("1 2 1", "3 1", "+1 +2 -3", 0)]
    [DataRow("", "1", "-1", 0)]
    [DataRow("1", "", "+1", 0)]
    public void StepsMatchByOriginAndNotByNumber(string current, string passed, string expected, int? first)
    {
        EvidenceStep[] left = Steps(current);
        EvidenceStep[] right = Steps(passed);

        (System.Collections.Immutable.ImmutableArray<EvidencePair> pairs, int? found) = EvidenceComparer.Compare(left, right);

        Assert.AreEqual(expected, string.Join(' ', pairs.Where(pair => pair.Kind != PairKind.Same).Select(pair => pair.Kind switch
        {
            PairKind.Added => "+" + left[pair.Current!.Value].Line,
            PairKind.Removed => "-" + right[pair.Passed!.Value].Line,
            _ => "!" + left[pair.Current!.Value].Line,
        })));
        Assert.AreEqual(first, found);
        Assert.AreEqual(left.Length, pairs.Count(pair => pair.Current is not null));
        Assert.AreEqual(right.Length, pairs.Count(pair => pair.Passed is not null));

        static EvidenceStep[] Steps(string text) =>
        [
            .. text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select((item, index) => new EvidenceStep { Order = index + 1, Line = item[0] - '0', State = item.EndsWith('!') ? "TimeoutException" : "Passed", DurationMs = index }),
        ];
    }

    /// <summary>Every pair of short runs keeps as many common steps as possible.</summary>
    [TestMethod]
    public void TheLongestCommonPartIsKept()
    {
        int[][] runs = [.. Enumerable.Range(0, 81).Select(number => new[] { number / 27, number / 9 % 3, number / 3 % 3, number % 3 })];
        foreach (int[] current in runs)
        {
            foreach (int[] passed in runs)
            {
                int kept = EvidenceComparer.Compare(Steps(current), Steps(passed)).Pairs.Count(pair => pair is { Current: not null, Passed: not null });
                Assert.AreEqual(Common(current, passed), kept, $"{string.Join(' ', current)} / {string.Join(' ', passed)}");
            }
        }

        static EvidenceStep[] Steps(int[] lines) => [.. lines.Select((line, index) => new EvidenceStep { Order = index, Line = line, State = "Passed" })];

        static int Common(ReadOnlySpan<int> first, ReadOnlySpan<int> second) => first.IsEmpty || second.IsEmpty ? 0
            : first[0] == second[0] ? 1 + Common(first[1..], second[1..])
            : Math.Max(Common(first[1..], second), Common(first, second[1..]));
    }

    [TestMethod]
    public void AnotherFileOperationOrControlIsAnotherStep()
    {
        EvidenceStep step = new() { Order = 1, Line = 1, Source = "A.feature", Operation = "Click", Selector = "#a", State = "Passed", DurationMs = 30 };

        Assert.IsNull(EvidenceComparer.Compare([step], [step with { Order = 7, Source = "a.FEATURE" }]).FirstDifference);
        Assert.AreEqual(20, EvidenceComparer.Compare([step], [step with { DurationMs = 10 }]).Pairs.Single().DifferenceMs);
        Assert.AreEqual(0, EvidenceComparer.Compare([step], [step with { Source = "B.feature" }]).FirstDifference);
        Assert.AreEqual(0, EvidenceComparer.Compare([step], [step with { Operation = "Fill" }]).FirstDifference);
        Assert.AreEqual(0, EvidenceComparer.Compare([step], [step with { Selector = "#b" }]).FirstDifference);
    }

    [TestMethod]
    [DataRow("ui.Click(\"Go\").ShouldDisplay(\"Rejected\")", "Click Display", "Rejected")]
    [DataRow("ui.Click(\"Go\").ShouldDisplay(\"Rejected\")", "Click", null)]
    [DataRow("ui.ShouldHaveValue(\"#Total\", Expected)", "Value", "10")]
    [DataRow("ui.ShouldHaveValue(\"#Total\", s.Name)", "Value", null)]
    [DataRow("ui.ShouldHaveValue(\"#Secret\", \"10\")", "Value", null)]
    [DataRow("ui.ShouldHaveValue(s.Name, \"10\")", "Value", null)]
    [DataRow("ui.ShouldHaveValue(\"#Total\")", "Value", null)]
    [DataRow("ui.ShouldHaveValue(expected: \"1\", selector: \"Go\")", "Value", null)]
    [DataRow("ui.InDialog(\"D\", d => Many(() => d.Click(\"A\")))", "Click", null)]
    [DataRow("ui.ShouldBeEnabled(\"Go\")", "Enabled", "Go")]
    [DataRow("ui.ShouldNotDisplay(\"Error\")", "Missing", "Error")]
    [DataRow("ui.ShouldNotDisplay(\"Error\")", "Display", null)]
    [DataRow("ui.ShouldNotDisplay(\"Error\")", "Missing Missing", null)]
    [DataRow("ui.ShouldNotDisplay(\"Error\")", "", null)]
    [DataRow("ui.Within(\"P\", p => p.Click(\"A\")).ShouldDisplay(\"B\")", "Click Display", "B")]
    [DataRow("Many(() => ui.ShouldDisplay(\"B\"))", "Display", null)]
    [DataRow("{ if (s.Name == \"\") ui.ShouldDisplay(\"A\"); }", "Display", null)]
    [DataRow("s.Click(\"Go\")", "Click", null)]
    [DataRow("Click(ui)", "Click", null)]
    [DataRow("ui.Click(\"Go\"))\n.Define(\"b\", (s, step) => ui.ShouldDisplay(\"C\")", "Click", null)]
    public async Task OnlyACertainConstantIsTheExpectedValue(string body, string operations, string? expected)
    {
        using CodeProject project = new();
        string path = project.Write("S.cs", $$"""
            using System;
            using TalosStep;
            using TalosStep.Gherkin;
            class S
            {
                const string Expected = "10";
                public string Name = "x";
                public void Click(string name) { }
                static void Many(Action action) { }
                static void Click(IDirect ui) { }
                static object All(IDirect ui) => new Bindings<S>().Define("a", (s, step) => {{body}});
            }
            """);
        SourceCode code = (await project.ReadAsync(Token)).Sources;
        int column = File.ReadAllLines(path)[10].IndexOf("Define", StringComparison.Ordinal) + 1;

        Assert.AreEqual(expected, ExpectedValue.Find(code, new SourcePosition(path, 11, column), operations.Split(' ', StringSplitOptions.RemoveEmptyEntries), ["Secret"]));
    }

    [TestMethod]
    public void ChangedPixelsAreMarked()
    {
        // The recording changes every colour a little, and that is no difference.
        byte[] first = [10, 20, 30, 255, 100, 100, 100, 255];
        byte[] second = [20, 20, 30, 255, 100, 100, 200, 255];

        (byte[] marked, double share) = PixelDifference.Mark(first, second);

        Assert.AreEqual(0.5, share);
        CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 255 }, marked[4..]);
        Assert.IsTrue(marked[0] == marked[1] && marked[1] == marked[2] && marked[3] == 255);
        CollectionAssert.AreEqual(
            new byte[] { 128, 128, 128, 255, 255, 255, 255, 255 },
            PixelDifference.Mark([0, 0, 0, 255, 255, 255, 255, 255], [0, 0, 0, 255, 255, 255, 255, 255]).Marked);
        Assert.AreEqual(0, PixelDifference.Mark([0, 0, 0, 255], [32, 0, 0, 255]).ChangedShare);
        Assert.AreEqual(1, PixelDifference.Mark([0, 0, 0, 255], [33, 0, 0, 255]).ChangedShare);
        Assert.AreEqual(0, PixelDifference.Mark(first, first).ChangedShare);
        Assert.AreEqual(0, PixelDifference.Mark([], []).ChangedShare);
    }

    [TestMethod]
    public void OnlyARecognizedAttemptCanBeDeleted()
    {
        EvidenceCleaner cleaner = new(reader);
        Assert.IsEmpty(cleaner.List(folder.PathOf("none")));
        string root = folder.PathOf("evidence");
        string first = EvidenceFolder.Write(root, "r1", "A-1", Outcome.Passed, [], ["failure.png", "shot-a.png", "recording.mp4"], VideoState.Retained);
        string second = EvidenceFolder.Write(root, "r1", "A-1", Outcome.Failed, [], attempt: 2);
        string moved = EvidenceFolder.Write(root, "r2", "A-1", Outcome.Failed, []);
        Directory.Move(moved, Path.Combine(root, "r2", "A-1", "attempt-09"));
        string other = folder.Write("evidence/r3/A-1/attempt-01/notes.txt", "mine");
        string outside = EvidenceFolder.Write(folder.PathOf("outside"), "r1", "A-1", Outcome.Failed, []);
        File.WriteAllText(Path.Combine(second, "notes.txt"), "mine");
        File.WriteAllText(Path.Combine(first, "failure.png"), "damaged");
        File.SetLastWriteTimeUtc(Path.Combine(first, "manifest.json"), DateTime.UtcNow.AddDays(1));

        System.Collections.Immutable.ImmutableArray<EvidenceItem> items = cleaner.List(root);
        CollectionAssert.AreEqual(new[] { first, second }, items.Select(item => item.Folder).ToArray());
        Assert.AreEqual(Directory.EnumerateFiles(first).Sum(path => new FileInfo(path).Length), items[0].Bytes);
        Assert.AreEqual(("r1", "A-1", 1, "Passed"), (items[0].RunId, items[0].CaseId, items[0].Attempt, items[0].Outcome));

        DeleteEvidenceResult result = cleaner.Delete(root, [first, second, outside, Path.GetDirectoryName(other)!, root, "relative"]);

        Assert.AreEqual(new DeleteEvidenceResult(2, 4), result);
        Assert.IsFalse(Directory.Exists(first));
        CollectionAssert.AreEqual(new[] { Path.Combine(second, "notes.txt") }, Directory.GetFiles(second));
        Assert.IsTrue(File.Exists(other) && Directory.Exists(outside) && Directory.Exists(root));
        File.Delete(Path.Combine(second, "notes.txt"));
        string last = EvidenceFolder.Write(root, "r4", "A-1", Outcome.Passed, []);
        Assert.AreEqual(1, cleaner.Delete(root, [last]).Deleted);
        Assert.IsFalse(Directory.Exists(folder.PathOf("evidence/r4")));
    }

    [TestMethod]
    public void AFolderInUseStays()
    {
        string path = EvidenceFolder.Write(folder.Root, "r", "A-1", Outcome.Passed, []);
        EvidenceCleaner cleaner = new(reader);
        if (OperatingSystem.IsWindows())
        {
            using FileStream open = new(Path.Combine(path, "steps.jsonl"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Assert.AreEqual(1, cleaner.Delete(folder.Root, [path]).Kept);

            DirectoryInfo closed = Directory.CreateDirectory(folder.PathOf("closed"));
            FileSystemAccessRule rule = new(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
            DirectorySecurity security = closed.GetAccessControl();
            security.AddAccessRule(rule);
            closed.SetAccessControl(security);
            try
            {
                Assert.HasCount(1, cleaner.List(folder.Root));
            }
            finally
            {
                security.RemoveAccessRule(rule);
                closed.SetAccessControl(security);
            }
        }
        else
        {
            Directory.CreateDirectory(folder.PathOf("closed"));
            File.SetUnixFileMode(folder.PathOf("closed"), UnixFileMode.None);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                Assert.HasCount(1, cleaner.List(folder.Root));
                Assert.AreEqual(1, cleaner.Delete(folder.Root, [path]).Kept);
            }
            finally
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(folder.PathOf("closed"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        Assert.IsTrue(File.Exists(Path.Combine(path, "manifest.json")));
    }

    [TestMethod]
    public void TheRevisionComesFromTheFilesOfGit()
    {
        const string commit = "0123456789abcdef0123456789abcdef01234567";
        string project = Path.GetDirectoryName(folder.Write("repo/src/p/x", ""))!;
        folder.Write("repo/.git/HEAD", commit + "\n");
        Assert.AreEqual(commit[..10], GitRevision.Read(project));
        folder.Write("repo/.git/HEAD", commit[..10]);
        Assert.AreEqual(commit[..10], GitRevision.Read(project));
        folder.Write("repo/.git/HEAD", commit[..9]);
        Assert.IsNull(GitRevision.Read(project));
        folder.Write("repo/.git/HEAD", "ref: refs/heads/main\n");
        Assert.IsNull(GitRevision.Read(project));
        folder.Write("repo/.git/packed-refs", $"# pack\n{commit} refs/heads/main\n");
        Assert.AreEqual(commit[..10], GitRevision.Read(project));
        folder.Write("repo/.git/refs/heads/main", "fedcba9876543210\n");
        Assert.AreEqual("fedcba9876", GitRevision.Read(project));
        folder.Write("repo/.git/worktrees/w/HEAD", "ref: refs/heads/main");
        folder.Write("repo/.git/worktrees/w/commondir", "../..\n");
        folder.Write("linked/.git", "gitdir: ../repo/.git/worktrees/w\n");
        Assert.AreEqual("fedcba9876", GitRevision.Read(folder.PathOf("linked")));

        folder.Write("linked/.git", "other");
        Assert.IsNull(GitRevision.Read(folder.PathOf("linked")));
        folder.Write("linked/.git", "gitdir: gone");
        Assert.IsNull(GitRevision.Read(folder.PathOf("linked")));
        folder.Write("repo/.git/secret", commit);
        folder.Write("repo/secret", commit);
        foreach (string head in new[] { "ref: refs/../../secret", "ref: secret", "short", "not a commit at all" })
        {
            folder.Write("repo/.git/HEAD", head);
            Assert.IsNull(GitRevision.Read(project));
        }

        Assert.IsNull(GitRevision.Read(Path.GetPathRoot(folder.Root)!));
    }

    private void Fill(string name, int length) =>
        File.WriteAllText(folder.PathOf(name), File.ReadAllText(folder.PathOf(name)).PadRight(length));

    private void Grow(string name, long length)
    {
        using FileStream file = new(folder.PathOf(name), FileMode.Open);
        file.SetLength(length);
    }
}
