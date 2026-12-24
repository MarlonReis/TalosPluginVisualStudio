using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Results;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Host;
using TalosStep.Ide.Host.Lsp;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>What the C# editor asks, while files change on disk.</summary>
[TestClass]
public sealed class NavigatorTests
{
    private const string Suite = "static class AFeatureTests { static object Bind(ScenarioCase item) => new Bindings<int>().Define(\"ready\", (w, s) => { }).Bind(item); }";

    private readonly EditorProject project = new();
    private readonly AnalysisWorkspace workspace = AnalysisWorkspace.CreateDefault();
    private Navigator navigator;

    public NavigatorTests() => navigator = Create(FolderWatcher.Start);

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestCleanup]
    public void Cleanup()
    {
        navigator.Dispose();
        project.Dispose();
    }

    [TestMethod]
    public async Task ChangesOnDiskAreSeen()
    {
        string steps = project.Write("S.cs", Suite);
        project.Write("A.feature", "Feature: A\nScenario: s\nGiven ready");
        await CountAsync(steps, 1);
        await CountAsync(steps, 1);

        project.Write("Sub/B.feature", "Feature: B\nScenario: s\nGiven ready");
        await CountAsync(steps, 2);
        Directory.Move(project.Folder.PathOf("P/Sub"), project.Folder.PathOf("P/bin"));
        await CountAsync(steps, 1);
        project.Write("notes.txt", "x");
        await CountAsync(steps, 1);
    }

    [TestMethod]
    public async Task LostChangesReadTheProjectAgain()
    {
        Action lost = () => { };
        navigator.Dispose();
        navigator = Create((_, _, whenLost) =>
        {
            lost = whenLost;
            return Stream.Null;
        });
        string steps = project.Write("S.cs", Suite);
        await CountAsync(steps, 0);
        project.Write("A.feature", "Feature: A\nScenario: s\nGiven ready");

        // A watched project is not read again without a reason.
        Assert.AreEqual(0, (await navigator.ListUsagesAsync(steps, Token)).Definitions.Single().Cases.Count);
        lost();

        Assert.AreEqual(1, (await navigator.ListUsagesAsync(steps, Token)).Definitions.Single().Cases.Count);
    }

    [TestMethod]
    public async Task AChangedFolderReadsTheProjectAgain()
    {
        // The real watcher can report more than the folder, so this one reports nothing else.
        Action<string, bool> changed = (_, _) => { };
        navigator.Dispose();
        navigator = Create((_, whenChanged, _) =>
        {
            changed = whenChanged;
            return Stream.Null;
        });
        string steps = project.Write("S.cs", Suite);
        Assert.AreEqual(0, (await navigator.ListUsagesAsync(steps, Token)).Definitions.Single().Cases.Count);
        string feature = project.Write("Sub/A.feature", "Feature: A\nScenario: s\nGiven ready");
        changed(project.Write("notes.txt", "x"), true);
        Assert.AreEqual(0, (await navigator.ListUsagesAsync(steps, Token)).Definitions.Single().Cases.Count);

        changed(Path.GetDirectoryName(feature)!, true);

        Assert.AreEqual(1, (await navigator.ListUsagesAsync(steps, Token)).Definitions.Single().Cases.Count);
    }

    [TestMethod]
    public async Task FolderThatCannotBeWatchedIsReadEachTime()
    {
        navigator.Dispose();
        navigator = Create((_, _, _) => throw new IOException("limit"));
        string steps = project.Write("S.cs", Suite);
        Assert.AreEqual(0, (await navigator.ListUsagesAsync(steps, Token)).Definitions.Single().Cases.Count);

        project.Write("A.feature", "Feature: A\nScenario: s\nGiven ready");

        Assert.AreEqual(1, (await navigator.ListUsagesAsync(steps, Token)).Definitions.Single().Cases.Count);
    }

    [TestMethod]
    public async Task FilesOfOtherProjectsHaveNoAnswer()
    {
        project.Write("P.csproj", "<Project />");
        string steps = project.Write("S.cs", Suite);
        string feature = project.Write("A.feature", "Feature: A\nScenario: s\nGiven ready");

        UsageListResult none = await navigator.ListUsagesAsync(steps, Token);
        Assert.AreEqual((0, false), (none.Definitions.Count, none.IsPartial));
        Assert.AreEqual(0, (await navigator.ListResultsAsync(feature, Token)).Cases.Count);
        Assert.AreEqual(RenameRefusal.NotFound, (await RenameAsync(new SourcePosition(steps, 1, 1), "ready", "x")).Refusal);
        EngineException failure = await Assert.ThrowsExactlyAsync<EngineException>(() => navigator.ListUsagesAsync("S.cs", Token));
        Assert.AreEqual(ProtocolErrorCodes.InvalidDocument, failure.ErrorCode);
    }

    [TestMethod]
    public async Task ResultsBelongToTheScenario()
    {
        string feature = project.Write("A.feature", "Feature: A\n@A-1\nScenario: s\nGiven ready\n@A-2\nScenario: t\nGiven ready");

        CaseResultInfo[] results = [.. (await navigator.ListResultsAsync(feature, Token)).Cases];

        Assert.AreEqual(new CaseResultInfo("A-1", 3, null), results[0]);
        Assert.AreEqual(new CaseResultInfo("A-2", 6, new CaseResult(CaseOutcome.Passed, 5)), results[1]);
        Assert.AreEqual(0, (await navigator.ListResultsAsync(feature + ".missing", Token)).Cases.Count);
    }

    [TestMethod]
    public async Task RenameHasOneBasedPlacesAndTheOriginalText()
    {
        string steps = project.Write("S.cs", Suite);
        string feature = project.Write("A.feature", "Feature: A\nScenario: s\nGiven ready");
        SourcePosition definition = (await navigator.ListUsagesAsync(steps, Token)).Definitions.Single().Definition.Position;

        RenameSentenceResult result = await RenameAsync(definition, "ready", "prepared");
        RenameSentenceResult old = await RenameAsync(definition, "other", "prepared");
        RenameSentenceResult invalid = await RenameAsync(definition, "ready", " ");

        Assert.AreEqual(RenameRefusal.None, result.Refusal);
        CollectionAssert.AreEqual(new[] { steps, feature }, result.Files.Select(file => file.Path).ToArray());
        Assert.AreEqual(Suite, result.Files[0].OriginalText);
        int column = Suite.IndexOf("\"ready\"", StringComparison.Ordinal) + 1;
        Assert.AreEqual(new TextEditInfo(1, column, 1, column + 7, "\"prepared\""), result.Files[0].Edits.Single());
        Assert.AreEqual(new TextEditInfo(3, 7, 3, 12, "prepared"), result.Files[1].Edits.Single());
        Assert.AreEqual(RenameRefusal.NotFound, old.Refusal);
        Assert.AreEqual(RenameRefusal.NotFound, (await RenameAsync(definition with { Line = 9 }, "ready", "prepared")).Refusal);
        Assert.AreEqual(RenameRefusal.InvalidText, invalid.Refusal);
    }

    private Navigator Create(Func<string, Action<string, bool>, Action, IDisposable> watch) => new(workspace, new StepMatcher(), new OneResult(), watch);

    private Task<RenameSentenceResult> RenameAsync(SourcePosition definition, string oldText, string newText) =>
        navigator.RenameAsync(new RenameSentenceRequest { Definition = definition, OldText = oldText, NewText = newText }, Token);

    /// <summary>The system reports a change after some time.</summary>
    private async Task CountAsync(string path, int expected)
    {
        for (int attempt = 0; ; attempt++)
        {
            int actual = (await navigator.ListUsagesAsync(path, Token)).Definitions.Single().Cases.Count;
            if (actual == expected || attempt == 200)
            {
                Assert.AreEqual(expected, actual);
                return;
            }

            await Task.Delay(50, Token);
        }
    }

    private sealed class OneResult : ICaseResults
    {
        public Func<FeatureDocument, string, CaseResult?> Open(ProjectSnapshot project) => (_, caseId) => caseId == "A-2" ? new CaseResult(CaseOutcome.Passed, 5) : null;
    }
}
