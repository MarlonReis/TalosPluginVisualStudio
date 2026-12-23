using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Cases;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Tests;

/// <summary>The panel with the cases, without Visual Studio.</summary>
[TestClass]
public sealed class CasesTests
{
    private const string Project = "/s/App.Tests/App.Tests.csproj";
    private const string Feature = "/s/App.Tests/A.feature";

    private static readonly CaseResult Passed = new(CaseOutcome.Passed, 5);
    private static readonly CaseResult Failed = new(CaseOutcome.Failed, 5);

    private readonly CultureInfo language = CultureInfo.CurrentUICulture;
    private readonly FakeShell shell = new() { Projects = [Project] };
    private readonly ScriptedHost host = new();
    private readonly OpenDocuments documents = new();
    private CaseListResult list = Sample();
    private RunCenter runs = null!;
    private CasesModel model = null!;

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestInitialize]
    public void Create()
    {
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        host.Answer = (method, request, _) => method switch
        {
            ProtocolInfo.ListCasesMethod => Task.FromResult<object>(list),
            ProtocolInfo.StartRunMethod => Task.FromResult<object>(
                new RunInfo { Id = "r", ProjectFile = Project, CaseIds = ((RunRequest)request).CaseIds, State = RunState.Queued }),
            _ => new TaskCompletionSource<object>().Task,
        };
        HostService service = new(host, new FakeSolutions(new SolutionInfo(Path.Combine(Path.GetTempPath(), "App.sln"), [])));
        FakeLog log = new();
        runs = new RunCenter(service, shell, new QuietSupport(), new QuietSupport(), log);
        model = new CasesModel(new CaseSource(service, shell, runs), runs, shell, documents, log);
    }

    [TestCleanup]
    public void Restore()
    {
        model.Dispose();
        CultureInfo.CurrentUICulture = language;
    }

    [TestMethod]
    public async Task CasesAreGroupedByFileRuleAndOutline()
    {
        await model.LoadAsync(Token);

        CollectionAssert.AreEqual(
            new[]
            {
                "0 App.Tests [1 passed, 1 failed] \u2717",
                "16 A.feature [1 passed, 1 failed] \u2717",
                "32 A-1  first [passed] \u2713",
                "32 rule one [1 failed] \u2717",
                "48 A-2  second [failed] \u2717",
                "48 outline 1 (2 examples) [] ",
                "64 O-1  outline 1 [not run] ",
                "64 O-2  outline 2 [not run] ",
                "16 Bad.feature [has errors] !",
            },
            model.Rows.Select(row => $"{row.Margin.Split(',')[0]} {row.Text} [{row.Result}] {row.Mark}").ToArray());
        CollectionAssert.AreEqual(
            new[] { null, "1:1", "3:1", "6:1", "6:1", "9:1", "13:1", "14:1", "1:1" },
            model.Rows.Select(row => row.Node.Place is { } place ? $"{place.Line}:{place.Column}" : null).ToArray());
        Assert.AreEqual("4 cases: 1 passed, 1 failed", model.Totals);
        Assert.AreEqual("@smoke", model.Rows[2].Tags);
        CollectionAssert.AreEqual(new[] { "", "smoke", "xml" }, model.Tags.Select(item => item.Value).ToArray());
    }

    [TestMethod]
    public async Task OnlyAFileWithErrorsIsShownWithoutCases()
    {
        list = new CaseListResult
        {
            IsPartial = false, Features = [new CaseFeature { Path = "/s/App.Tests/Empty.feature", Name = "E", IsValid = true, Cases = [] }],
        };
        await model.LoadAsync(Token);
        Assert.IsEmpty(model.Rows);
        Assert.AreEqual("0 cases", model.Totals);

        list = new CaseListResult
        {
            IsPartial = false, Features = [.. Sample().Features, new CaseFeature { Path = "/s/App.Tests/Empty.feature", Name = "E", IsValid = true, Cases = [] }],
        };
        await model.LoadAsync(Token);
        Assert.AreEqual("Bad.feature", model.Rows[^1].Text);

        model.Search = "first";
        CollectionAssert.AreEqual(new[] { "App.Tests", "A.feature", "A-1  first" }, model.Rows.Select(row => row.Text).ToArray());
    }

    [TestMethod]
    public void AGroupPassedOnlyWhenEveryCasePassed()
    {
        CaseResult passed = new(CaseOutcome.Passed, 5);
        CaseNode group = new("g", 0, "g", string.Empty, Project, ["A-1", "A-2"], [passed, null]) { IsGroup = true };

        Assert.AreEqual(string.Empty, new CaseRow(group, null).Mark);
        Assert.AreEqual("\u2713", new CaseRow(group with { Results = [passed, passed] }, null).Mark);
    }

    [TestMethod]
    [DataRow("a-2", "", "All", "A-2")]
    [DataRow("SECOND", "", "All", "A-2")]
    [DataRow("xm", "", "All", "A-2")]
    [DataRow("", "smoke", "All", "A-1 A-2")]
    [DataRow("", "", "Failed", "A-2")]
    [DataRow("", "", "Passed", "A-1")]
    [DataRow("", "", "NotRun", "O-1 O-2")]
    [DataRow("", "", "Skipped", "")]
    [DataRow("", "", "Outdated", "")]
    [DataRow("none", "", "All", "")]
    public async Task FiltersChooseWhatIsShownAndRun(string search, string tag, string result, string expected)
    {
        await model.LoadAsync(Token);

        model.Search = search;
        model.Tag = tag;
        model.ResultFilterValue = result;

        Assert.AreEqual(expected, string.Join(' ', model.Rows.Where(row => !row.IsGroup).Select(row => row.Node.CaseIds[0])));
        await ExecuteAsync(model.RunShown);
        RunRequest? request = host.Requests.Select(item => item.Request).OfType<RunRequest>().SingleOrDefault();
        Assert.AreEqual(expected, string.Join(' ', request?.CaseIds ?? []));
        Assert.AreEqual(expected.Length == 0 ? 1 : 0, shell.Told.Count);
    }

    [TestMethod]
    public async Task AnUpdateKeepsTheRowsTheSelectionAndTheClosedGroups()
    {
        await model.LoadAsync(Token);
        CaseRow kept = model.Rows[2];
        FilterChoice smoke = model.Tags[1];
        model.Selected = kept;
        await ExecuteAsync(model.Toggle, model.Rows[3].Key);
        Assert.IsFalse(model.Rows.Any(row => row.Text.StartsWith("A-2", StringComparison.Ordinal)));
        List<NotifyCollectionChangedAction> changes = [];
        model.Rows.CollectionChanged += (_, e) => changes.Add(e.Action);

        list = Sample(extra: new CaseItem(Case("A-0", "new", 2), null), first: Failed);
        await model.LoadAsync(Token);

        Assert.AreSame(smoke, model.Tags[1]);
        Assert.AreSame(kept, model.Selected);
        Assert.AreSame(kept, model.Rows[3]);
        Assert.AreEqual("failed", kept.Result);
        Assert.AreEqual("A-0  new", model.Rows[2].Text);
        Assert.AreEqual("\u25B8", model.Rows[4].Expander);
        CollectionAssert.AreEqual(new[] { NotifyCollectionChangedAction.Add }, changes);
        await ExecuteAsync(model.Toggle, model.Rows[4].Key);
        Assert.AreEqual("A-2  second", model.Rows[5].Text);
    }

    [TestMethod]
    public async Task RowsRunDebugAndOpenTheirPlace()
    {
        await model.LoadAsync(Token);
        CaseRow outline = model.Rows.Single(row => row.Text.StartsWith("outline 1 (", StringComparison.Ordinal));

        await ExecuteAsync(model.Debug, outline.Key);
        await ExecuteAsync(model.Open, model.Rows.Single(row => row.Text.StartsWith("O-2", StringComparison.Ordinal)).Key);
        await ExecuteAsync(model.Open, model.Rows[0].Key);
        await ExecuteAsync(model.Open, "missing");
        await ExecuteAsync(model.Run, "missing");
        await ExecuteAsync(model.Run, model.Rows[^1].Key);

        RunRequest request = host.Requests.Select(item => item.Request).OfType<RunRequest>().Single();
        CollectionAssert.AreEqual(new[] { "O-1", "O-2" }, request.CaseIds.ToArray());
        Assert.IsTrue(request.IsDebug);
        Assert.AreEqual(Project, request.ProjectFile);
        Assert.AreEqual(Feature + ":14:1", shell.Opened.Single());
        CaseRow[] running = [.. model.Rows.Where(row => row.Mark == "\u25B6")];
        Assert.AreEqual("in the queue", running[0].Result);
        Assert.AreEqual(2, running.Length);
    }

    [TestMethod]
    public async Task FailedCasesAndAllCasesUseTheNewestList()
    {
        await ExecuteAsync(model.RunFailed);
        await ExecuteAsync(model.RunAll);

        RunRequest[] requests = [.. host.Requests.Select(item => item.Request).OfType<RunRequest>()];
        Assert.AreEqual("A-2", requests[0].CaseIds.Single());
        Assert.AreEqual(4, requests[1].CaseIds.Count);
        list = new CaseListResult { IsPartial = false, Features = [] };
        await ExecuteAsync(model.RunFailed);
        await ExecuteAsync(model.RunAll);
        CollectionAssert.AreEqual(new[] { Strings.CasesNoneFailed, Strings.CasesNone }, shell.Told);
        await model.LoadAsync(Token);
        Assert.AreEqual(Strings.CasesNone, model.Message);
        Assert.IsEmpty(model.Rows);
    }

    [TestMethod]
    public async Task AClosedProjectShowsOnlyItsLine()
    {
        await model.LoadAsync(Token);
        string project = model.Rows[0].Key;
        await ExecuteAsync(model.Toggle);
        Assert.AreEqual(9, model.Rows.Count);
        await ExecuteAsync(model.Toggle, project);
        Assert.AreEqual(project, model.Rows.Single().Key);
        await ExecuteAsync(model.RunAll);
        Assert.AreEqual(4, host.Requests.Select(item => item.Request).OfType<RunRequest>().Single().CaseIds.Count);
    }

    [TestMethod]
    public async Task ACategoryThatIsGoneIsNoLongerChosen()
    {
        await model.LoadAsync(Token);
        model.Tag = "smoke";
        list = Sample(new CaseItem(Case("A-0", "zero", 1, null, null, "new"), Passed));
        await model.LoadAsync(Token);
        Assert.AreEqual("smoke", model.Tag);
        model.Tag = "xml";
        list = new CaseListResult
        {
            IsPartial = true,
            Features = [new CaseFeature { Path = Feature, IsValid = true, Cases = [new(Case("A-1", "first", 3, null, null, "smoke"), Passed)] }],
        };
        await model.LoadAsync(Token);

        Assert.AreEqual((string.Empty, Strings.CasesPartial), (model.Tag, model.Message));
        CollectionAssert.AreEqual(new[] { "", "smoke" }, model.Tags.Select(item => item.Value).ToArray());
        Assert.IsTrue(CaseTree.Matches(new(Case("A-1", "x", 1), new CaseResult(CaseOutcome.Skipped, 0)), new CaseQuery("", "", (ResultFilter)99)));
    }

    [TestMethod]
    [DataRow(CaseOutcome.Failed, "\u2717")]
    [DataRow(CaseOutcome.BuildFailed, "\u2717")]
    [DataRow(CaseOutcome.Cancelled, "?")]
    [DataRow(CaseOutcome.NotFound, "?")]
    [DataRow(CaseOutcome.Unknown, "?")]
    [DataRow(CaseOutcome.Skipped, "\u2013")]
    [DataRow(CaseOutcome.Passed, "\u2713")]
    public void AResultHasItsMarkAndItsName(CaseOutcome outcome, string mark)
    {
        CaseResult result = new(outcome, 0);
        CaseRow row = new(new CaseNode("k", 1, "t", "", Project, ["A-1"], [result]), null);
        Assert.AreEqual("t, " + UsageText.Of(result), row.RunName);
        Assert.AreEqual(Strings.Skipped, UsageText.Name((CaseOutcome)99));
        Assert.AreEqual(mark, row.Mark);
        string name = UsageText.Of(result);
        Assert.AreEqual(name.Length > 0, UsageText.Of(result with { IsOutdated = true }).StartsWith(name, StringComparison.Ordinal));
        Assert.AreNotEqual(name, UsageText.Of(result with { IsOutdated = true }));
        Assert.AreEqual(Strings.NotRun, UsageText.Of((CaseResult?)null));
    }

    [TestMethod]
    public async Task ARunThatEndsReadsTheCasesAgain()
    {
        TaskCompletionSource<object> end = new();
        int reads = 0;
        host.Answer = (method, request, _) => method switch
        {
            ProtocolInfo.ListCasesMethod => Count(),
            ProtocolInfo.StartRunMethod => Task.FromResult<object>(new RunInfo { Id = "r", ProjectFile = Project, CaseIds = ["A-1"], State = RunState.Queued }),
            _ => end.Task,
        };
        model.SetVisible(true);
        await UntilAsync(() => model.Rows.Count > 0);
        await ExecuteAsync(model.Run, model.Rows.First(row => row.Text.StartsWith("A-1", StringComparison.Ordinal)).Key);

        // Only the end of a run changes the results. This is longer than the pause before a new reading.
        await Task.Delay(700, Token);
        Assert.AreEqual(1, Volatile.Read(ref reads));
        end.SetResult(new RunChangesResult
        {
            Number = 1, Runs = [new RunInfo { Id = "r", ProjectFile = Project, CaseIds = ["A-1"], State = RunState.Finished }], OpenRuns = [], Output = [], Live = [],
        });
        await UntilAsync(() => Volatile.Read(ref reads) > 1);
        Assert.IsFalse(host.Requests.Select(item => item.Request).OfType<RunRequest>().Single().IsDebug);

        Task<object> Count()
        {
            Interlocked.Increment(ref reads);
            return Task.FromResult<object>(list);
        }
    }

    private async Task UntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; !condition(); attempt++)
        {
            Assert.IsLessThan(1000, attempt);
            await Task.Delay(10, Token);
        }
    }

    [TestMethod]
    public async Task AnOldAnswerDoesNotReplaceANewOne()
    {
        TaskCompletionSource<object> slow = new();
        host.Answer = (_, _, _) => slow.Task;
        Task first = model.LoadAsync(Token);
        host.Answer = (_, _, _) => Task.FromResult<object>(list);
        await model.LoadAsync(Token);

        slow.SetResult(new CaseListResult { IsPartial = true, Features = [] });
        await first;

        Assert.AreEqual(9, model.Rows.Count);
        Assert.AreEqual(string.Empty, model.Message);
    }

    [TestMethod]
    public async Task ThePanelOnlyReadsWhileItIsVisible()
    {
        documents.Update("/s/x.feature", "a");
        await Task.Delay(700, Token);
        Assert.IsTrue(host.Requests.IsEmpty);

        model.SetVisible(true);
        for (int attempt = 0; model.Rows.Count == 0 && attempt < 300; attempt++)
        {
            await Task.Delay(10, Token);
        }

        Assert.AreEqual(9, model.Rows.Count);
    }

    [TestMethod]
    public void LinesThatChangeTheirPlaceKeepTheirObject()
    {
        ObservableList<CaseRow> rows = [];
        CaseNode[] nodes = [.. "abcdef".Select(letter => new CaseNode(letter.ToString(), 0, letter.ToString(), "", Project, ["x"], [null]))];
        Sync(rows, nodes);
        CaseRow b = rows[1];

        Sync(rows, [nodes[5], nodes[1], new CaseNode("n", 0, "n", "", Project, ["x"], [null]), nodes[0]]);

        Assert.AreEqual("fbna", string.Concat(rows.Select(row => row.Key)));
        Assert.AreSame(b, rows[1]);
        Sync(rows, [nodes[5], nodes[0]]);
        Assert.AreEqual("fa", string.Concat(rows.Select(row => row.Key)));
        Sync(rows, [nodes[0]]);
        Assert.AreEqual("a", string.Concat(rows.Select(row => row.Key)));
        Sync(rows, []);
        Assert.IsEmpty(rows);
    }

    [TestMethod]
    public async Task TwoThousandCasesAreFast()
    {
        list = new CaseListResult
        {
            IsPartial = false,
            Features =
            [
                .. Enumerable.Range(0, 40).Select(file => new CaseFeature
                {
                    Path = $"/s/App.Tests/F{file:00}.feature",
                    Name = "F",
                    IsValid = true,
                    Cases = [.. Enumerable.Range(0, 50).Select(index => new CaseItem(Case($"F{file}-{index}", $"title {index}", index * 3), index % 2 == 0 ? Passed : null))],
                }),
            ],
        };
        Stopwatch watch = Stopwatch.StartNew();
        await model.LoadAsync(Token);
        TimeSpan first = watch.Elapsed;
        watch.Restart();
        await model.LoadAsync(Token);
        TimeSpan second = watch.Elapsed;
        watch.Restart();
        model.Search = "F7-";
        TimeSpan filter = watch.Elapsed;

        Assert.AreEqual(52, model.Rows.Count);
        TestContext.WriteLine($"2,000 cases: first {first.TotalMilliseconds:0} ms, update {second.TotalMilliseconds:0} ms, filter {filter.TotalMilliseconds:0} ms.");
        Console.WriteLine($"2,000 cases: first {first.TotalMilliseconds:0} ms, update {second.TotalMilliseconds:0} ms, filter {filter.TotalMilliseconds:0} ms.");
        Assert.IsTrue(first + second + filter < TimeSpan.FromSeconds(2));
    }

    private static void Sync(ObservableList<CaseRow> rows, IReadOnlyList<CaseNode> nodes) =>
        RowSync.Apply(rows, nodes, row => row.Key, node => node.Key, node => new CaseRow(node, null), (row, node) => row.Update(node, null));

    private async Task ExecuteAsync(IAsyncCommand command, string? parameter = null) => await command.ExecuteAsync(parameter, null!, Token);

    private static CaseInfo Case(string id, string title, int line, string? rule = null, int? example = null, params string[] tags) => new()
    {
        Id = id,
        Title = title,
        Line = line,
        Rule = rule,
        ExampleLine = example,
        Tags = [id, .. tags],
    };

    private static CaseListResult Sample(CaseItem? extra = null, CaseResult? first = null) => new()
    {
        IsPartial = false,
        Features =
        [
            new CaseFeature
            {
                Path = Feature,
                Name = "A",
                IsValid = true,
                Cases =
                [
                    .. extra is null ? Array.Empty<CaseItem>() : [extra],
                    new(Case("A-1", "first", 3, null, null, "smoke"), first ?? Passed),
                    new(Case("A-2", "second", 6, "rule one", null, "smoke", "xml"), Failed),
                    new(Case("O-1", "outline 1", 9, "rule one", 13), null),
                    new(Case("O-2", "outline 2", 9, "rule one", 14), null),
                ],
            },
            new CaseFeature { Path = "/s/App.Tests/Bad.feature", IsValid = false, Cases = [] },
        ],
    };

    private sealed class QuietSupport : IRunSupport, IRunOutput
    {
        public Task<bool> KeepsVideosAsync(CancellationToken cancellationToken) => Task.FromResult(false);

        public Task KeepVideosAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> IsWantedAsync(RunNotice notice, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task TurnOffAsync(RunNotice notice, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task PrepareAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> AttachAsync(DebugTarget target, CancellationToken cancellationToken) => Task.FromResult(true);

        public void WriteLine(string line)
        {
        }
    }
}
