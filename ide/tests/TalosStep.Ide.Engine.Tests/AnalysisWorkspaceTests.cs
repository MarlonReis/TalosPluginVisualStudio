using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class AnalysisWorkspaceTests
{
    private const string Feature = "Feature: F\n@A-1\nScenario: s\nGiven a";

    private readonly TestFolder folder = new();
    private readonly CountingAnalyzer analyzer = new();
    private readonly CountingLoader loader = new();
    private string project = null!;
    private string feature = null!;

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestInitialize]
    public void Initialize()
    {
        project = folder.Write("P/P.csproj", "");
        feature = folder.Write("P/Login.feature", Feature);
        folder.Write("P/Steps.cs", Steps("a"));
    }

    [TestCleanup]
    public void Cleanup() => folder.Dispose();

    /// <summary>Scenario @IDE-002.</summary>
    [TestMethod]
    public async Task TwoSuitesMayDefineTheSameSentence()
    {
        const string text = "Feature: F\nScenario: s\nGiven I validate the file";
        folder.Write("P/One.feature", text);
        folder.Write("P/Two.feature", text);
        foreach (string suite in new[] { "One", "Two" })
        {
            folder.Write($"P/{suite}.cs",
                $$"""
                partial class {{suite}}FeatureTests
                {
                    Task RunCaseAsync(ScenarioCase item) =>
                        new Bindings<int>().Define("I validate the file", (w, s) => { }).Bind(item).RunAsync(1, default);
                }
                """);
        }

        AnalysisWorkspace workspace = Create();
        foreach (string suite in new[] { "One", "Two" })
        {
            StepMatchResult result = await workspace.MatchAsync(Request(folder.PathOf($"P/{suite}.feature")), Token);

            Assert.IsTrue(result.IsAssociationCertain);
            StepMatch step = result.Steps.Single();
            Assert.AreEqual(StepStatus.Matched, step.Status);
            Assert.AreEqual(folder.PathOf($"P/{suite}.cs"), step.Definitions.Single().Path);
        }
    }

    [TestMethod]
    public async Task ListsDescribeTheProject()
    {
        folder.Write("P/Other.feature", Feature);
        AnalysisWorkspace workspace = Create();

        FeatureListResult features = await workspace.ListFeaturesAsync(project, Token);
        BindingListResult bindings = await workspace.ListBindingsAsync(project, Token);

        CollectionAssert.AreEqual(
            new[] { "Login.feature", "Other.feature" }, features.Features.Select(item => Path.GetFileName(item.Path)).ToArray());
        Assert.AreEqual(("F", 0), (features.Features[0].Name, features.Features[0].Version));
        Assert.IsTrue(features.Features[0].IsValid);
        Assert.AreEqual("A-1", features.Features[0].Cases.Single().Id);
        Assert.AreEqual(DiagnosticCode.DuplicateCaseId, features.Diagnostics.Single().Code);
        Assert.IsTrue(features.IsPartial && bindings.IsPartial);
        Assert.AreEqual("a", bindings.Targets.Single().Registries.Single().Definitions.Single().Text);
        Assert.AreEqual(1, loader.Count);
    }

    [TestMethod]
    public async Task OnlyTheChangedFeatureIsAnalyzedAgainAndCloseChangesAreJoined()
    {
        folder.Write("P/Other.feature", Feature);
        AnalysisWorkspace workspace = Create();
        await workspace.ListFeaturesAsync(project, Token);
        analyzer.Paths.Clear();

        for (int version = 1; version <= 5; version++)
        {
            Change(workspace, feature, version, Feature + version);
        }

        FeatureResult result = await workspace.AnalyzeAsync(Request(feature), Token);

        Assert.AreEqual(5, result.Version);
        CollectionAssert.AreEqual(new[] { feature }, analyzer.Paths);
    }

    [TestMethod]
    public async Task OldAnalysisNeverReplacesANewOne()
    {
        AnalysisWorkspace workspace = Create();
        await workspace.AnalyzeAsync(Request(feature, "Feature: new\nScenario: s\nGiven a", 3), Token);

        FeatureResult result = await workspace.AnalyzeAsync(Request(feature, "Feature: old\nScenario: s\nGiven a", 2), Token);

        Assert.AreEqual((3, "new"), (result.Version, result.Name));
        result = await workspace.AnalyzeAsync(Request(feature, "Feature: other\nScenario: s\nGiven a", 3), Token);
        Assert.AreEqual((3, "new"), (result.Version, result.Name));
    }

    [TestMethod]
    public async Task ChangeOfCodeChangesTheMatch()
    {
        AnalysisWorkspace workspace = Create();
        Assert.AreEqual(StepStatus.Matched, await StatusAsync(workspace));
        analyzer.Paths.Clear();

        string steps = folder.PathOf("P/Steps.cs");
        Change(workspace, steps, 1, Steps("b"));
        Assert.AreEqual(StepStatus.Undefined, await StatusAsync(workspace));

        Change(workspace, steps, 2, null);
        Assert.AreEqual(StepStatus.Matched, await StatusAsync(workspace));

        File.Delete(steps);
        Change(workspace, steps, 3, null);
        Assert.AreEqual(StepStatus.Undefined, await StatusAsync(workspace));

        Change(workspace, folder.PathOf("P/New.cs"), 1, Steps("a"));
        Change(workspace, folder.PathOf("P/obj/New.cs"), 1, Steps("a"));
        Change(workspace, folder.PathOf("Q/New.cs"), 1, Steps("a"));
        Change(workspace, folder.PathOf("P/notes.txt"), 1, "a");
        Assert.AreEqual(StepStatus.Matched, await StatusAsync(workspace));
        Assert.HasCount(1, (await workspace.ListBindingsAsync(project, Token)).Targets.Single().Registries);
        Assert.IsEmpty(analyzer.Paths);
        Assert.AreEqual(1, loader.Count);
    }

    [TestMethod]
    public async Task ChangeBeforeTheFirstRequestIsUsed()
    {
        AnalysisWorkspace workspace = Create();
        Change(workspace, feature, 4, "Feature: typed\nScenario: s\nGiven a");

        FeatureListResult result = await workspace.ListFeaturesAsync(project, Token);

        Assert.AreEqual((4, "typed"), (result.Features.Single().Version, result.Features.Single().Name));
    }

    [TestMethod]
    public async Task FeaturesAppearAndDisappear()
    {
        AnalysisWorkspace workspace = Create();
        await workspace.ListFeaturesAsync(project, Token);
        string added = folder.Write("P/Added.feature", Feature);
        Change(workspace, added, 1, null);
        Assert.HasCount(2, (await workspace.ListFeaturesAsync(project, Token)).Features);

        File.Delete(added);
        Change(workspace, added, 2, null);
        Change(workspace, folder.Write("Q/Outside.feature", Feature), 1, null);
        Assert.HasCount(1, (await workspace.ListFeaturesAsync(project, Token)).Features);
        await AssertFailsAsync(ProtocolErrorCodes.InvalidDocument, () => workspace.AnalyzeAsync(Request(added), Token));
    }

    [TestMethod]
    [DataRow("P/P.csproj")]
    [DataRow("Directory.Build.props")]
    [DataRow("Directory.Build.targets")]
    public async Task ProjectChangeReloadsTheProject(string file)
    {
        AnalysisWorkspace workspace = Create();
        await workspace.ListFeaturesAsync(project, Token);

        Change(workspace, folder.PathOf(file), 1, null);
        await workspace.ListFeaturesAsync(project, Token);
        await workspace.ListFeaturesAsync(project, Token);

        Assert.AreEqual(2, loader.Count);
    }

    [TestMethod]
    public async Task ClosedProjectIsForgotten()
    {
        string other = folder.Write("Q/Q.csproj", "");
        AnalysisWorkspace workspace = Create();
        await workspace.ListFeaturesAsync(project, Token);
        await workspace.ListFeaturesAsync(other, Token);

        workspace.Close(project);
        await workspace.ListFeaturesAsync(other, Token);
        Assert.AreEqual(2, loader.Count);
        await workspace.ListFeaturesAsync(project, Token);
        Assert.AreEqual(3, loader.Count);
    }

    [TestMethod]
    public async Task LeastRecentProjectIsDropped()
    {
        string second = folder.Write("Q/Q.csproj", "");
        string third = folder.Write("R/R.csproj", "");
        AnalysisWorkspace workspace = Create(new WorkspaceLimits { Projects = 2 });
        foreach (string path in new[] { project, second, project, third, project })
        {
            await workspace.ListFeaturesAsync(path, Token);
        }

        Assert.AreEqual(3, loader.Count);
        await workspace.ListFeaturesAsync(second, Token);
        Assert.AreEqual(4, loader.Count);
    }

    [TestMethod]
    public async Task TrustReachesTheLoaderAndForgetsProjects()
    {
        AnalysisWorkspace workspace = Create();
        await workspace.ListFeaturesAsync(project, Token);
        Assert.IsFalse(loader.WasTrusted);

        workspace.SetTrust(TestFolder.Everything);
        workspace.SetTrust(TestFolder.Everything);
        await workspace.ListFeaturesAsync(project, Token);

        Assert.IsTrue(loader.WasTrusted);
        Assert.AreEqual(2, loader.Count);
    }

    [TestMethod]
    public async Task LimitsLeaveFilesOut()
    {
        folder.Write("P/Z.cs", "");
        loader.IsPartial = false;
        Assert.IsFalse((await Create().ListBindingsAsync(project, Token)).IsPartial);

        BindingListResult few = await Create(new WorkspaceLimits { SourceFiles = 1 }).ListBindingsAsync(project, Token);
        Assert.IsTrue(few.IsPartial);
        int files = Directory.GetFiles(folder.PathOf("P"), "*.cs").Length;
        Assert.IsFalse((await Create(new WorkspaceLimits { SourceFiles = files }).ListBindingsAsync(project, Token)).IsPartial);

        int length = (int)Directory.GetFiles(folder.PathOf("P")).Max(path => new FileInfo(path).Length);
        Assert.IsFalse((await Create(new WorkspaceLimits { FileSize = length }).ListBindingsAsync(project, Token)).IsPartial);
        AnalysisWorkspace small = Create(new WorkspaceLimits { FileSize = 60 });
        Assert.IsTrue((await small.ListBindingsAsync(project, Token)).IsPartial);
        Change(small, folder.PathOf("P/Steps.cs"), 1, "class S { }");
        Assert.IsFalse((await small.ListBindingsAsync(project, Token)).IsPartial);
        FeatureResult whole = await small.AnalyzeAsync(Request(feature, "Feature: " + new string('x', 51), 1), Token);
        Assert.DoesNotContain(DiagnosticCode.TooLarge, whole.Diagnostics.Select(item => item.Code));
        FeatureResult typed = await small.AnalyzeAsync(Request(feature, Feature + new string('x', 60), 2), Token);
        Assert.AreEqual(DiagnosticCode.TooLarge, typed.Diagnostics.Single().Code);
        Assert.AreEqual("The file is too large to analyze.", typed.Diagnostics.Single().Message);
        Assert.AreEqual((1, 1, 1), (typed.Diagnostics.Single().Position.Line, typed.Diagnostics.Single().Position.Column, typed.Diagnostics.Single().EndColumn));
        Assert.AreEqual((1, 1), (typed.Diagnostics.Single().Position.Line, typed.Diagnostics.Single().Position.Column));
    }

    [TestMethod]
    public async Task UnreadableFilesAreReported()
    {
        AnalysisWorkspace workspace = Create();
        await workspace.ListFeaturesAsync(project, Token);
        File.WriteAllBytes(feature, [0xC3, 0x28]);
        Change(workspace, feature, 1, null);

        FeatureResult result = await workspace.AnalyzeAsync(Request(feature), Token);

        Assert.IsFalse(result.IsValid);
        Assert.IsNull(result.Name);
        Assert.AreEqual(DiagnosticCode.Unreadable, result.Diagnostics.Single().Code);
        Assert.IsFalse((await Create().ListFeaturesAsync(project, Token)).Features.Single().IsValid);
    }

    [TestMethod]
    public async Task InvalidPathsAreRefused()
    {
        AnalysisWorkspace workspace = Create();

        await AssertFailsAsync(ProtocolErrorCodes.InvalidProject, () => workspace.ListFeaturesAsync("P.csproj", Token));
        await AssertFailsAsync(ProtocolErrorCodes.InvalidProject, () => workspace.ListFeaturesAsync(folder.PathOf("P/None.csproj"), Token));
        await AssertFailsAsync(ProtocolErrorCodes.InvalidProject, () => workspace.ListFeaturesAsync(feature, Token));
        await AssertFailsAsync(ProtocolErrorCodes.InvalidDocument, () => workspace.AnalyzeAsync(Request("a.feature"), Token));
        await AssertFailsAsync(ProtocolErrorCodes.InvalidDocument, () => workspace.AnalyzeAsync(Request(project), Token));
        await AssertFailsAsync(ProtocolErrorCodes.InvalidDocument, () => workspace.AnalyzeAsync(Request(folder.PathOf("P/No/None.feature")), Token));
        Assert.ThrowsExactly<EngineException>(() => Change(workspace, "a.cs", 1, null));
        Assert.ThrowsExactly<EngineException>(() => workspace.Close("P.csproj"));
    }

    [TestMethod]
    public async Task FailedRequestKeepsTheChanges()
    {
        AnalysisWorkspace workspace = Create();
        await workspace.ListFeaturesAsync(project, Token);
        Change(workspace, feature, 1, "Feature: typed\nScenario: s\nGiven a");
        using CancellationTokenSource source = new();
        analyzer.BeforeAnalysis = source.Cancel;

        await Assert.ThrowsAsync<OperationCanceledException>(() => workspace.ListFeaturesAsync(project, source.Token));
        analyzer.BeforeAnalysis = null;

        Assert.AreEqual("typed", (await workspace.ListFeaturesAsync(project, Token)).Features.Single().Name);
    }

    [TestMethod]
    public async Task RequestsOfOneProjectWaitForEachOther()
    {
        AnalysisWorkspace workspace = Create();

        await Task.WhenAll(Enumerable.Range(1, 20).Select(version => Task.Run(
            async () =>
            {
                FeatureResult result = await workspace.AnalyzeAsync(Request(feature, Feature, version), Token);
                Assert.IsGreaterThanOrEqualTo(version, result.Version);
            },
            Token)));

        Assert.AreEqual(1, loader.Count);
    }

    private static string Steps(string sentence) =>
        $"class Steps {{ object all = new Bindings<int>().Define(\"{sentence}\", (w, s) => {{ }}); }}";

    private static void Change(AnalysisWorkspace workspace, string path, int version, string? text) =>
        workspace.Change([new DocumentChange { Path = path, Version = version, Text = text }]);

    private static async Task AssertFailsAsync(int code, Func<Task> action) =>
        Assert.AreEqual(code, (await Assert.ThrowsExactlyAsync<EngineException>(action)).ErrorCode);

    private AnalysisWorkspace Create(WorkspaceLimits? limits = null) =>
        new(loader, analyzer, new StepMatcher(), new CaseCatalog(), limits ?? new WorkspaceLimits());

    private FeatureRequest Request(string path, string? text = null, int version = 0) =>
        new() { ProjectFile = project, Path = path, Text = text, Version = version };

    private async Task<StepStatus> StatusAsync(AnalysisWorkspace workspace) =>
        (await workspace.MatchAsync(Request(feature), Token)).Steps.Single().Status;

    private sealed class CountingLoader : IProjectLoader
    {
        public int Count { get; private set; }

        public bool WasTrusted { get; private set; }

        public bool IsPartial { get; set; } = true;

        public async Task<ProjectSources> LoadAsync(string projectFile, bool isTrusted, CancellationToken cancellationToken)
        {
            Count++;
            WasTrusted = isTrusted;
            return await new ProjectLoader().LoadAsync(projectFile, false, cancellationToken) with { IsPartial = IsPartial };
        }
    }

    private sealed class CountingAnalyzer : IFeatureAnalyzer
    {
        public List<string> Paths { get; } = [];

        public Action? BeforeAnalysis { get; set; }

        public FeatureDocument Analyze(
            string path, string text, int version, FeatureDocument? previous, CancellationToken cancellationToken)
        {
            BeforeAnalysis?.Invoke();
            lock (Paths)
            {
                Paths.Add(path);
            }

            return new FeatureAnalyzer().Analyze(path, text, version, previous, cancellationToken);
        }
    }
}
