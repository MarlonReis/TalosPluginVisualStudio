using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Navigation;
using TalosStep.Ide.Engine.Results;
using TalosStep.Ide.Engine.Running;
using TalosStep.Ide.Engine.Settings;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>The filter, the result files and the history of results.</summary>
[TestClass]
public sealed class RunHistoryTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly TestFolder folder = new();

    public TestContext TestContext { get; set; } = null!;

    public void Dispose() => folder.Dispose();

    [TestMethod]
    public void FilterEscapesTheOperators() =>
        Assert.AreEqual(@"TestCategory=a\(b\)\&c\|d\=e\!f\~g\\h", CaseFilter.Split([@"a(b)&c|d=e!f~g\h"], 0, CaseFilter.LongestCommand).Single().Filter);

    [TestMethod]
    public void FilterFillsTheCommandToItsLimit()
    {
        Assert.AreEqual(31_743, CaseFilter.LongestCommand);
        Assert.AreEqual(8, CaseFilter.LengthOf("a\"\\"));
        string both = CaseFilter.Split(["A-1", "A-2"], 0, CaseFilter.LongestCommand).Single().Filter;
        Assert.AreEqual("TestCategory=A-1|TestCategory=A-2", both);

        // The limit counts the quotation marks of each term, so it is reached a little early and never late.
        // An empty filter would run every test of the project.
        Assert.AreEqual("TestCategory=A-1", CaseFilter.Split(["A-1"], 0, 5).Single().Filter);
        int room = CaseFilter.LengthOf("TestCategory=A-1") * 2 + 1;
        Assert.AreEqual(1, CaseFilter.Split(["A-1", "A-2"], 10, room + 10).Length);
        ImmutableArray<(string Filter, ImmutableArray<string> CaseIds)> split = CaseFilter.Split(["A-1", "A-2"], 10, room + 9);
        CollectionAssert.AreEqual(new[] { "TestCategory=A-1", "TestCategory=A-2" }, split.Select(item => item.Filter).ToArray());
        Assert.AreEqual("A-2", split[1].CaseIds.Single());
        Assert.IsTrue(CaseFilter.Split(Enumerable.Range(1, 5000).Select(number => $"XML-{number}"), 500, CaseFilter.LongestCommand)
            .All(item => CaseFilter.LengthOf(item.Filter) + 500 <= CaseFilter.LongestCommand));
    }

    [TestMethod]
    [DataRow("XML-001", true)]
    [DataRow("my file-3-0", true)]
    [DataRow(" ", false)]
    [DataRow("A\n1", false)]
    public void IdsWithControlCharactersAreInvalid(string id, bool expected) => Assert.AreEqual(expected, CaseFilter.IsValid(id));

    [TestMethod]
    public void EvidenceIsTheFolderOfTheManifest()
    {
        TrxText.Write(folder.PathOf("r"), ("A-1", "Passed", "bad date"), ("A-2", "Passed", "2026-01-01T00:00:00Z"));
        string manifest = folder.Write("r/D/In/e1/PC/manifest.json", "{}");

        ImmutableArray<TrxResult> results = TrxReader.ReadFolder(folder.PathOf("r"))!.Value;

        Assert.IsNull(results[0].EvidenceFolder);
        Assert.AreEqual(DateTime.MaxValue, results[0].EndUtc);
        Assert.AreEqual(Path.GetDirectoryName(manifest), results[1].EvidenceFolder);
        Assert.AreEqual(Start, results[1].EndUtc);
    }

    [TestMethod]
    public void AFileWithoutDetailsStillHasItsOutcome()
    {
        folder.Write("r/a.trx", "<TestRun><UnitTestResult outcome=\"Passed\" /><UnitTestResult outcome=\"?\" duration=\"x\"><ResultFile path=\"picture.png\" /></UnitTestResult></TestRun>");

        ImmutableArray<TrxResult> results = TrxReader.ReadFolder(folder.PathOf("r"))!.Value;

        CollectionAssert.AreEqual(new[] { CaseOutcome.Passed, CaseOutcome.Failed }, results.Select(item => item.Outcome).ToArray());
        Assert.IsTrue(results.All(item => item.DurationMs == 0 && item.Categories.IsEmpty));
    }

    [TestMethod]
    public void AFolderWithoutResultsHasNoAnswer()
    {
        Assert.IsNull(TrxReader.ReadFolder(folder.Root));
        Assert.IsNull(TrxReader.ReadFolder(folder.PathOf("none")));
    }

    [TestMethod]
    public void HistoryKeepsTheLastResultsOfEachCase()
    {
        RunHistory history = new(folder.PathOf(".vs/TalosStep"), entriesForCase: 2);

        history.Add([Entry("A-1", 1), Entry("A-2", 1)]);
        history.Add([Entry("a-1", 2)]);
        history.Add([Entry("A-1", 3)]);

        RunHistory next = new(folder.PathOf(".vs/TalosStep"));
        CollectionAssert.AreEqual(new[] { 3, 2 }, next.List("/p.csproj", "A-1").Select(entry => entry.DateUtc.Minute).ToArray());
        Assert.AreEqual(1, next.List("/p.csproj", "A-2").Count);
        Assert.AreEqual(0, next.List("/q.csproj", "A-2").Count);
    }

    [TestMethod]
    public void HistoryHasALargestSize()
    {
        RunHistory history = new(folder.Root, longestFile: 1000);

        history.Add(Enumerable.Range(1, 50).Select(number => Entry($"A-{number}", number)));

        Assert.IsLessThanOrEqualTo(1000, new FileInfo(folder.PathOf("results.json")).Length);
        Assert.AreEqual(1, history.List("/p.csproj", "A-50").Count);
        Assert.AreEqual(0, history.List("/p.csproj", "A-1").Count);

        int length = File.ReadAllText(folder.PathOf("results.json")).Length;
        int count = history.List("/p.csproj", "A-49").Count;
        RunHistory full = new(folder.Root, longestFile: length);
        full.Add([]);
        Assert.AreEqual(count, full.List("/p.csproj", "A-49").Count);
        Assert.AreEqual(length, File.ReadAllText(folder.PathOf("results.json")).Length);

        RunHistory tiny = new(folder.PathOf("tiny"), longestFile: 5);
        tiny.Add([Entry("A-1", 1)]);
        Assert.AreEqual(0, tiny.List("/p.csproj", "A-1").Count);
    }

    [TestMethod]
    public void ADamagedOrBlockedFileOnlyLosesTheHistory()
    {
        folder.Write("results.json", "{");
        RunHistory history = new(folder.Root);
        Assert.AreEqual(0, history.List("/p.csproj", "A-1").Count);

        folder.Write("file", "");
        RunHistory blocked = new(folder.PathOf("file"));
        blocked.Add([Entry("A-1", 1)]);
        Assert.AreEqual(1, blocked.List("/p.csproj", "A-1").Count);
    }

    [TestMethod]
    public async Task AResultOlderThanTheTestsIsOutdated()
    {
        using CodeProject project = new();
        string feature = project.Write("A.feature", "Feature: A\n@A-1\nScenario: s\nGiven a\n@A-2\nScenario: t\nGiven a");
        string other = project.Write("B.feature", "Feature: B\n@B-1\nScenario: s\nGiven a");
        string code = project.Write("S.cs", "class S { }");
        string assembly = project.Write("bin/Debug/net10.0/" + Path.GetFileNameWithoutExtension(project.ProjectFile) + ".dll", "");
        string[] files = [feature, other, code, assembly, project.ProjectFile];
        Array.ForEach(files, file => File.SetLastWriteTimeUtc(file, Start));
        ProjectSnapshot snapshot = await project.ReadAsync(TestContext.CancellationToken);
        RunHistory history = new(folder.Root);
        history.Add([Entry("A-1", 5, project.ProjectFile), Entry("B-1", 5, project.ProjectFile)]);

        Assert.IsNull(history.Open(snapshot)(snapshot.Find(feature)!, "A-2"));
        Assert.IsFalse(IsOutdated(feature, "A-1"));
        DateTime end = history.Open(snapshot)(snapshot.Find(feature)!, "A-1")!.DateUtc;
        foreach (string file in new[] { feature, code })
        {
            File.SetLastWriteTimeUtc(file, end);
            Assert.IsFalse(IsOutdated(feature, "A-1"), file);
        }

        File.SetLastWriteTimeUtc(code, Start);
        File.SetLastWriteTimeUtc(feature, Start.AddMinutes(6));
        Assert.IsTrue(IsOutdated(feature, "A-1"));
        Assert.IsFalse(IsOutdated(other, "B-1"));
        foreach (string file in new[] { code, assembly, project.ProjectFile })
        {
            File.SetLastWriteTimeUtc(file, Start.AddMinutes(6));
            Assert.IsTrue(IsOutdated(other, "B-1"), file);
            File.SetLastWriteTimeUtc(file, Start);
        }

        bool IsOutdated(string path, string id) => history.Open(snapshot)(snapshot.Find(path)!, id)!.IsOutdated;
    }

    [TestMethod]
    public async Task CasesHaveTheirLastResult()
    {
        using CodeProject project = new();
        project.Write("A.feature", "Feature: A\n@A-1\nScenario: s\nGiven a\n@A-2\nScenario: t\nGiven a");
        project.Write("B.feature", "nothing");
        ProjectSnapshot snapshot = await project.ReadAsync(TestContext.CancellationToken);
        RunHistory history = new(folder.Root);
        history.Add([Entry("A-2", 5, project.ProjectFile)]);

        CaseListResult result = new UsageFinder(new StepMatcher(), history).ListCases(snapshot, new CaseCatalog());

        CaseFeature valid = result.Features.Single(item => item.IsValid);
        Assert.AreEqual("A", valid.Name);
        Assert.IsNull(valid.Cases[0].Result);
        Assert.AreEqual(CaseOutcome.Passed, valid.Cases[1].Result!.Outcome);
        Assert.IsNull(result.Features.Single(item => !item.IsValid).Name);
    }

    [TestMethod]
    public async Task ADebugRunKnowsTheLimitsInCode()
    {
        Assert.AreEqual(4, DebugLimits.Variables.Count);
        Assert.IsTrue(DebugLimits.Variables.All(item => int.Parse(item.Value, System.Globalization.CultureInfo.InvariantCulture) >= 60_000));
        using CodeProject project = new();
        string code = project.Write("S.cs", """
            using System;
            using TalosStep;
            class S
            {
                Suite A() => Talos.Configure().Application("app")
                    .StepTimeout(TimeSpan.FromSeconds(1)).Build();
            }
            """);
        SourcePosition place = DebugLimits.FindFixed((await project.ReadAsync(TestContext.CancellationToken)).Sources, TestContext.CancellationToken).Single();
        Assert.AreEqual((code, 6), (place.Path, place.Line));
    }

    private static HistoryEntry Entry(string id, int minute, string project = "/p.csproj") =>
        new(project, id, CaseOutcome.Passed, Start.AddMinutes(minute), 10, null);
}
