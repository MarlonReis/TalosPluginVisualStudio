using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Core;
using TalosStep.Ide.Engine.Evidence;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Results;
using TalosStep.Ide.Engine.Settings;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Host;
using TalosStep.Ide.Host.Lsp;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>The evidence of a run together with the history and the code of its project.</summary>
[TestClass]
public sealed class EvidenceServiceTests : IDisposable
{
    private const string Feature = """
        Feature: A
          Scenario Outline: validate <file>
            Given the file <file>
            Then the status is rejected
            Examples:
              | caseId  | file  |
              | XML-001 | a.xml |
              | XML-003 | b.xml |
        """;

    private readonly CodeProject project = new();
    private readonly TestFolder folder = new();
    private readonly AnalysisWorkspace workspace = AnalysisWorkspace.CreateDefault();
    private readonly RunHistory history;
    private readonly Navigator navigator;
    private readonly EvidenceService service;

    public EvidenceServiceTests()
    {
        project.Write("A.feature", Feature);
        project.Write("S.cs", """
            using TalosStep;
            using TalosStep.Gherkin;
            class S
            {
                static Bindings<S> All(IDirect ui) => new Bindings<S>()
                    .Define("ready", (s, step) => { })
                    .Define("the status is rejected", (s, step) => ui.ShouldDisplay("Rejected"));
            }
            """);
        history = new RunHistory(folder.PathOf("history"));
        StepMatcher matcher = new();
        navigator = new Navigator(workspace, matcher, new NoResults(), FolderWatcher.Start);
        service = new EvidenceService(navigator, new SettingsEditor(navigator.ReadAsync, _ => null), () => history, matcher);
    }

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    private string Root => Path.Combine(Path.GetDirectoryName(project.ProjectFile)!, "artifacts", "evidence");

    public void Dispose()
    {
        navigator.Dispose();
        project.Dispose();
        folder.Dispose();
    }

    /// <summary>Acceptance @IDE-009, except the picture of the recording, which needs Windows.</summary>
    [TestMethod]
    public async Task TheFailedCheckIsExplainedAndComparedWithTheLastPass()
    {
        string passed = EvidenceFolder.Write(Root, "r1", "XML-003", Outcome.Passed, [EvidenceFolder.Step(1, 3), EvidenceFolder.Step(2, 4, Operation.Display, duration: 100)]);
        string failed = EvidenceFolder.Write(
            Root, "r2", "XML-003", Outcome.TimedOut,
            [EvidenceFolder.Step(1, 3, offset: 0), EvidenceFolder.Step(2, 4, Operation.Display, "TimeoutException", 200, duration: 5000), EvidenceFolder.Step(3, 99, Operation.Screenshot)],
            ["recording.mp4"], VideoState.Retained);
        Add("XML-003", CaseOutcome.Passed, 1, passed, "0123456789", EvidenceDescriber.HashOf(Feature));
        Add("XML-003", CaseOutcome.Failed, 2, failed + Path.DirectorySeparatorChar, "fedcba9876", "other");

        EvidenceAttempt attempt = (await service.ReadAsync(Request(failed), Token)).Attempt!;
        EvidenceComparison comparison = await service.CompareAsync(Request(failed), Token);

        EvidenceStep step = attempt.Steps[attempt.FailedStep!.Value];
        Assert.AreEqual(("Then the status is rejected", "Rejected", 200d, 4), (step.Sentence, step.Expected, step.OffsetMs, step.Position!.Line));
        Assert.AreEqual(project.PathOf("S.cs"), step.Definition!.Path);
        Assert.AreEqual((8, "fedcba9876", true), (attempt.ExampleLine, attempt.Revision, attempt.HasFeatureChanged));
        Assert.AreEqual(2, attempt.DateUtc!.Value.Day);
        Assert.AreEqual("Given the file b.xml", attempt.Steps[0].Sentence);
        Assert.IsNull(attempt.Steps[0].Expected);
        Assert.IsGreaterThan(0, step.LimitMs!.Value);
        Assert.AreEqual((null, null), (attempt.Steps[2].Sentence, attempt.Steps[2].LimitMs));

        Assert.AreEqual((EvidenceStatus.Valid, 1), (comparison.PassedStatus, comparison.FirstDifference));
        Assert.AreEqual((PairKind.OtherState, 4900d), (comparison.Pairs[1].Kind, comparison.Pairs[1].DifferenceMs!.Value));
        Assert.AreEqual(("0123456789", false), (comparison.Passed!.Revision, comparison.Passed.HasFeatureChanged));
    }

    [TestMethod]
    public async Task ACaseThatIsGoneStillShowsItsFiles()
    {
        project.Write("talosstep.json", "{ \"stepTimeoutMs\": 7000 }");
        string old = EvidenceFolder.Write(Root, "r1", "OLD-1", Outcome.Failed, [EvidenceFolder.Step(1, 3, state: "TimeoutException")]);

        EvidenceAttempt attempt = (await service.ReadAsync(Request(old, "OLD-1"), Token)).Attempt!;

        Assert.AreEqual((null, null, null, null), (attempt.Steps[0].Sentence, attempt.HasFeatureChanged, attempt.Revision, attempt.ExampleLine));
        Assert.AreEqual(7000, attempt.Steps[0].LimitMs);
        Assert.AreEqual(EvidenceStatus.OtherCase, (await service.ReadAsync(Request(old), Token)).Status);
    }

    [TestMethod]
    public async Task WithoutAPassedRunThereIsNothingToCompare()
    {
        string failed = EvidenceFolder.Write(Root, "r2", "XML-003", Outcome.Failed, []);
        Assert.AreEqual(EvidenceStatus.Missing, (await service.CompareAsync(Request(failed), Token)).PassedStatus);

        Add("XML-003", CaseOutcome.Passed, 1, null);
        Assert.AreEqual(EvidenceStatus.Missing, (await service.CompareAsync(Request(failed), Token)).PassedStatus);

        // Evidence that is damaged says so. The folder of the run itself is never the other side.
        folder.Write("bad/manifest.json", "{");
        Add("XML-003", CaseOutcome.Passed, 2, folder.PathOf("bad"));
        Assert.AreEqual(EvidenceStatus.Corrupt, (await service.CompareAsync(Request(failed), Token)).PassedStatus);
        Add("XML-003", CaseOutcome.Passed, 3, failed);
        Assert.AreEqual(EvidenceStatus.Corrupt, (await service.CompareAsync(Request(failed), Token)).PassedStatus);
        Assert.AreEqual(EvidenceStatus.Missing, (await service.CompareAsync(Request(folder.PathOf("none")), Token)).PassedStatus);

        // An attempt of another machine can have no project here.
        EvidenceRequest foreign = new(failed, null, null);
        Assert.AreEqual("XML-003", (await service.ReadAsync(foreign, Token)).Attempt!.CaseId);
        Assert.AreEqual(EvidenceStatus.Missing, (await service.CompareAsync(foreign, Token)).PassedStatus);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TheFolderOfTheSettingsIsTheOneToClean(bool isChanged)
    {
        string root = isChanged ? folder.PathOf("other") : Root;
        if (isChanged)
        {
            project.Write("talosstep.json", $"{{ \"evidenceDirectory\": {System.Text.Json.JsonSerializer.Serialize(root)} }}");
        }

        string path = EvidenceFolder.Write(root, "r", "XML-001", Outcome.Passed, []);
        EvidenceItem item = (await service.ListAsync(project.ProjectFile, Token)).Items.Single();

        Assert.AreEqual(path, item.Folder);
        Assert.AreEqual(new DeleteEvidenceResult(1, 0), await service.DeleteAsync(new DeleteEvidenceRequest(project.ProjectFile, [item.Folder]), Token));
        Assert.IsFalse(Directory.Exists(path));
    }

    [TestMethod]
    public async Task AFolderThatTheCodeCalculatesFallsBackToTheDefault()
    {
        project.Write("C.cs", """
            using TalosStep;
            class C { Suite A(string x, System.TimeSpan t) => Talos.Configure().Application("app").StepTimeout(t).Evidence(evidence => evidence.Directory(x)).Build(); }
            """);
        string path = EvidenceFolder.Write(Root, "r", "XML-001", Outcome.Passed, []);

        Assert.AreEqual(path, (await service.ListAsync(project.ProjectFile, Token)).Items.Single().Folder);
        project.Write("C.cs", """
            using TalosStep;
            class C { Suite A(System.TimeSpan t) => Talos.Configure().Application("app").StepTimeout(t).Build(); }
            """);
        string failed = EvidenceFolder.Write(Root, "r2", "XML-003", Outcome.Failed, [EvidenceFolder.Step(1, 3)]);
        Assert.IsNull((await service.ReadAsync(Request(failed), Token)).Attempt!.Steps[0].LimitMs);
    }

    private static EvidenceRequest Request(string folder, string caseId, string project) => new(folder, caseId, project);

    private EvidenceRequest Request(string path, string caseId = "XML-003") => Request(path, caseId, project.ProjectFile);

    private void Add(string caseId, CaseOutcome outcome, int day, string? path, string? revision = null, string? hash = null) =>
        history.Add([new HistoryEntry(project.ProjectFile, caseId, outcome, new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc), 5, path) { Revision = revision, FeatureHash = hash }]);

    private sealed class NoResults : ICaseResults
    {
        public Func<TalosStep.Ide.Engine.Features.FeatureDocument, string, CaseResult?> Open(ProjectSnapshot project) => (_, _) => null;
    }
}
