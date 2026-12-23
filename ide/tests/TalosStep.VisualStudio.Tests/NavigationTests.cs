using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Tests;

/// <summary>The part of the navigation that does not need Visual Studio.</summary>
[TestClass]
public sealed class NavigationTests
{
    private static readonly DefinitionUsages First = Definition("a", 2, 6, 2, 30, Case("A-1", 3, CaseOutcome.Passed), Case("A-2", 9, CaseOutcome.Failed));
    private static readonly DefinitionUsages Second = Definition("a", 3, 6, 5, 4, Case("A-1", 3, CaseOutcome.Passed));

    private readonly CultureInfo language = CultureInfo.CurrentUICulture;
    private readonly CultureInfo culture = CultureInfo.CurrentCulture;

    [TestInitialize]
    public void UseEnglish() => CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    [TestCleanup]
    public void Restore() => (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture) = (language, culture);

    [TestMethod]
    public void TextsShowTheCountAndTheResults()
    {
        Assert.AreEqual("used by 2 cases | 1 passed, 1 failed", UsageText.Of(First));
        Assert.AreEqual("used by 1 case | 1 passed", UsageText.Of(Second));
        Assert.AreEqual("used by 0 cases", UsageText.Of(Definition(null, 1, 1, 1, 9)));
        Assert.AreEqual("used by 1 case", UsageText.Of(Definition("x", 1, 1, 1, 9, Case("A-1", 3, null))));
        (string text, string detail) = UsageText.OfMethod([First, Second, Definition(null, 1, 1, 1, 9)]);
        Assert.AreEqual("used by 2 cases | 1 passed, 1 failed", text);
        StringAssert.EndsWith(detail, "sentence not known: used by 0 cases");
        Assert.AreEqual("passed, 1.2 s", UsageText.Of([new CaseResultInfo("A", 1, new CaseResult(CaseOutcome.Passed, 1234))]));
        Assert.AreEqual("1 failed, 1 skipped, 0.1 s", UsageText.Of(
            [new CaseResultInfo("A", 1, new CaseResult(CaseOutcome.Skipped, 50)), new CaseResultInfo("B", 1, new CaseResult(CaseOutcome.Failed, 50))]));
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("pt-BR");
        Assert.AreEqual("usado por 1 caso | 1 passou", UsageText.Of(Second));
    }

    [TestMethod]
    [DataRow(2, 5, 1)]
    [DataRow(2, 6, 1)]
    [DataRow(2, 29, 1)]
    [DataRow(2, 30, 1)]
    [DataRow(1, 50, 0)]
    [DataRow(4, 1, 1)]
    [DataRow(5, 3, 1)]
    [DataRow(5, 4, 0)]
    public void CaretFindsTheDefinition(int line, int column, int expected) =>
        Assert.AreEqual(expected, UsageQuery.At(Usages(First, Second), line, column).Count);

    [TestMethod]
    public void QueriesNameDefinitionsAndSteps()
    {
        UsageListResult usages = Usages(First, Second);

        Assert.AreSame(Second, UsageQuery.At(usages, 4, 1).Single());
        Assert.AreSame(Second, UsageQuery.Between(usages, 3, 9).Single());
        CollectionAssert.AreEqual(new[] { "C|0|a", "C|1|a" }, UsageQuery.Identify(usages).Keys.ToArray());
        CollectionAssert.AreEqual(new[] { 4, 10 }, UsageQuery.StepsOf([First, Second]).Select(step => step.Line).ToArray());
    }

    [TestMethod]
    public void ListIsSeparatedByFeatureAndCase()
    {
        UsageNode definition = UsageNode.Create([First]).Single();

        Assert.AreEqual("a (used by 2 cases | 1 passed, 1 failed)", definition.Text);
        UsageNode feature = definition.Children.Single();
        Assert.AreEqual("Audit (Audit.feature)", feature.Text);
        Assert.IsNull(feature.Target);
        CollectionAssert.AreEqual(new[] { "A-1: Title (passed)", "A-2: Title (failed)" }, feature.Children.Select(item => item.Text).ToArray());
        Assert.AreEqual("4: a", feature.Children[0].Children.Single().Text);
        Assert.AreEqual(4, feature.Children[0].Children.Single().Target!.Line);
        Assert.IsTrue(feature.Children.All(item => item.Target!.Column == 1));
        CaseUsage ambiguous = new()
        {
            FeaturePath = "/A.feature", FeatureName = "A", CaseId = "X", Title = "T", Line = 1, Steps = [new StepUsage(new SourcePosition("/A.feature", 2, 1), "s", true)],
        };
        UsageNode item = UsageNode.Create([Definition("s", 1, 1, 1, 9, ambiguous)]).Single().Children.Single().Children.Single();
        Assert.AreEqual("X: T (not run)", item.Text);
        Assert.AreEqual("2: s (ambiguous)", item.Children.Single().Text);
    }

    [TestMethod]
    public void OpenDocumentsKeepTheNewestText()
    {
        OpenDocuments documents = new();
        int changes = 0;
        documents.Changed += () => changes++;

        documents.Open("/a.txt", "x");
        documents.Close("/a.cs");
        documents.Open("/a.cs", "1");
        documents.Open("/a.cs", "1");
        documents.Update("/b.FEATURE", "2");
        (int version, IReadOnlyList<DocumentChange> all) = documents.Since(0);
        Assert.IsFalse(documents.Close("/a.cs"));
        Assert.AreEqual(0, documents.Since(version).Changes.Count);
        Assert.IsTrue(documents.Close("/a.cs"));
        Assert.IsFalse(documents.Close("/a.cs"));

        CollectionAssert.AreEqual(new[] { "/a.cs", "/b.FEATURE" }, all.Select(item => item.Path).ToArray());
        DocumentChange closed = documents.Since(version).Changes.Single();
        Assert.IsNull(closed.Text);
        Assert.IsTrue(closed.Version > version);
        Assert.AreEqual(3, changes);

        documents.Open("/a.cs", "1");
        Assert.IsTrue(documents.Close("/a.cs"));

        // A text without a notice about its view still has one.
        documents.Open("/b.FEATURE", "2");
        Assert.IsFalse(documents.Close("/b.FEATURE"));
        Assert.IsTrue(documents.Close("/b.FEATURE"));
    }

    [TestMethod]
    public async Task DelayedActionRunsOnceAfterThePause()
    {
        int runs = 0;
        FakeLog log = new();
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using DelayedAction action = new(
            _ =>
            {
                runs++;
                done.TrySetResult();
                throw new InvalidOperationException("secret");
            },
            TimeSpan.FromMilliseconds(100),
            log);

        action.Request();
        action.Request();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await Task.Delay(300);
        action.Request();
        action.Dispose();
        action.Request();
        await Task.Delay(300);

        Assert.AreEqual(1, runs);
        Assert.AreEqual("The code information is not available: InvalidOperationException.", log.Messages.Single());
    }

    [TestMethod]
    public async Task RequestsSendOnlyTheNewDocuments()
    {
        OpenDocuments documents = new();
        documents.Open("/a.cs", "1");
        FakeSession session = new();
        await using HostConnection host = Connect(documents, (_, _) => Task.FromResult<IHostSession>(session));

        await host.InvokeAsync<bool>("/s", "m", "r", CancellationToken.None);
        await host.InvokeAsync<bool>("/s", "m", "r", CancellationToken.None);
        documents.Update("/a.cs", "2");
        await host.InvokeAsync<bool>("/s", "m", "r", CancellationToken.None);

        string change = ProtocolInfo.ChangeDocumentsMethod;
        CollectionAssert.AreEqual(new[] { change, "m", "m", change, "m" }, session.Requests.Select(item => item.Method).ToArray());
    }

    /// <summary>A process that ends during a request is replaced once, and the new one receives all documents.</summary>
    [TestMethod]
    public async Task LostRequestIsRepeatedOnce()
    {
        OpenDocuments documents = new();
        documents.Open("/a.cs", "1");
        List<FakeSession> sessions = [];
        await using HostConnection host = Connect(documents, (count, _) =>
        {
            FakeSession session = new() { Answer = method => method == "m" && count != 2 ? throw new HostStartException("lost") : true };
            sessions.Add(session);
            return Task.FromResult<IHostSession>(session);
        });

        Assert.IsTrue(await host.InvokeAsync<bool>("/s", "m", "r", CancellationToken.None));
        sessions[1].IsAlive = false;
        HostUnavailableException failure = await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => host.InvokeAsync<bool>("/s", "m", "r", CancellationToken.None));

        Assert.AreEqual(4, sessions.Count);
        Assert.IsTrue(sessions.All(session => session.Requests.Count == 2));
        Assert.AreEqual(HostFailure.Rejected, failure.Failure);
    }

    /// <summary>The real process counts the usages and prepares a rename, also with text that is not saved.</summary>
    [TestMethod]
    public async Task RealProcessAnswers()
    {
        using Solution solution = new();
        FakeLog log = new();
        OpenDocuments documents = new();
        await using HostConnection host = new(
            new ProcessHostLauncher(new HostProgram(DotnetCommand.Installed(), HostProcessTests.HostAssembly, log), TimeSpan.FromSeconds(20)),
            new RestartBudget(TimeProvider.System),
            documents,
            log);
        FakeSolutions solutions = new(new SolutionInfo(Path.Combine(solution.Root, "S.sln"), ["TalosStep"]));
        NavigationService navigation = new(host, solutions, new SolutionCloseWatcher(host), TimeProvider.System);

        DefinitionUsages before = (await navigation.ListUsagesAsync(solution.Steps, CancellationToken.None))!.Definitions.Single();
        documents.Open(solution.Feature, File.ReadAllText(solution.Feature) + "\n@A-2\nScenario: t\nGiven ready\n");
        DefinitionUsages after = (await navigation.ListUsagesAsync(solution.Steps, CancellationToken.None))!.Definitions.Single();
        RenameSentenceResult rename = (await navigation.RenameAsync(after.Definition.Position, "ready", "prepared", CancellationToken.None))!;
        ResultListResult results = (await navigation.ListResultsAsync(solution.Feature, CancellationToken.None))!;

        Assert.AreEqual("used by 1 case", UsageText.Of(before));
        Assert.AreEqual("used by 2 cases", UsageText.Of(after));
        CollectionAssert.AreEqual(new[] { 1, 2 }, rename.Files.Select(file => file.Edits.Count).ToArray());
        CollectionAssert.AreEqual(new CaseResult?[] { null, null }, results.Cases.Select(item => item.Result).ToArray());
        Assert.AreEqual(1, solutions.Reads);
        HostUnavailableException failure = await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => navigation.ListUsagesAsync("relative.cs", CancellationToken.None));
        Assert.AreEqual(HostFailure.Rejected, failure.Failure);
    }

    [TestMethod]
    public async Task OtherSolutionsStartNothing()
    {
        FakeHost host = new(() => throw new InvalidOperationException());
        FakeSolutions solutions = new(new SolutionInfo("/s/S.sln", ["Other"]));
        SolutionCloseWatcher watcher = new(host);
        FakeClock clock = new();
        NavigationService navigation = new(host, solutions, watcher, clock);

        Assert.IsNull(await navigation.ListUsagesAsync("/a.cs", CancellationToken.None));
        Assert.IsNull(await navigation.ListUsagesAsync("/a.cs", CancellationToken.None));
        Assert.AreEqual(1, solutions.Reads);
        clock.Now += NavigationService.MissingLifetime;
        Assert.IsNull(await navigation.ListResultsAsync("/a.feature", CancellationToken.None));
        Assert.AreEqual(2, solutions.Reads);
        watcher.Track("/s/S.sln");
        await watcher.OnSolutionChangedAsync("/t/T.sln");
        Assert.IsNull(await navigation.ListUsagesAsync("/a.cs", CancellationToken.None));
        Assert.AreEqual(3, solutions.Reads);
    }

    [TestMethod]
    public void EveryTextIsTranslated()
    {
        string[] english = Keys(CultureInfo.InvariantCulture);

        CollectionAssert.AreEqual(english, Keys(CultureInfo.GetCultureInfo("pt-BR")));
        foreach (RenameRefusal refusal in Enum.GetValues<RenameRefusal>().Where(item => item != RenameRefusal.None))
        {
            Assert.IsFalse(string.IsNullOrEmpty(UsageText.Explain(refusal)));
        }

        foreach (System.Reflection.PropertyInfo text in typeof(Strings).GetProperties().Where(item => item.PropertyType == typeof(string)))
        {
            CollectionAssert.Contains(english, text.Name);
        }
    }

    private static string[] Keys(CultureInfo culture)
    {
        ResourceSet texts = Strings.Manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!;
        return [.. texts.Cast<DictionaryEntry>().Select(item => (string)item.Key).Order(StringComparer.Ordinal)];
    }

    private static HostConnection Connect(OpenDocuments documents, Func<int, CancellationToken, Task<IHostSession>> launch) =>
        new(new FakeLauncher(launch), new RestartBudget(new FakeClock()), documents, new FakeLog());

    private static UsageListResult Usages(params DefinitionUsages[] definitions) => new() { IsPartial = false, Definitions = definitions };

    private static DefinitionUsages Definition(string? text, int line, int column, int endLine, int endColumn, params CaseUsage[] cases) => new()
    {
        Definition = new DefinitionInfo
        {
            Position = new SourcePosition("/S.cs", line, column), Text = text, Form = DefinitionForm.Sentence,
            Status = text is null ? DefinitionStatus.Unresolved : DefinitionStatus.Resolved, IsConditional = false,
        },
        End = new SourcePosition("/S.cs", endLine, endColumn),
        ContextType = "C",
        Cases = cases,
    };

    private static CaseUsage Case(string id, int line, CaseOutcome? outcome) => new()
    {
        FeaturePath = "/Audit.feature",
        FeatureName = "Audit",
        CaseId = id,
        Title = "Title",
        Line = line,
        Steps = [new StepUsage(new SourcePosition("/Audit.feature", line + 1, 7), "a", false)],
        Result = outcome is { } known ? new CaseResult(known, 5) : null,
    };

    /// <summary>A small project that uses TalosStep.</summary>
    internal sealed class Solution : IDisposable
    {
        public Solution()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "P.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="TalosStep" /></ItemGroup></Project>""");
            File.WriteAllText(Feature, "Feature: Audit\n@A-1\nScenario: s\nGiven ready\n");
            File.WriteAllText(Steps, """
                using TalosStep.Core;
                using TalosStep.Gherkin;
                static class AuditFeatureTests { static object Bind(ScenarioCase item) => new Bindings<int>().Define("ready", (w, s) => { }).Bind(item); }
                """);
        }

        public string Root { get; } = Directory.CreateTempSubdirectory("talos").FullName;

        public string Feature => Path.Combine(Root, "Audit.feature");

        public string Steps => Path.Combine(Root, "S.cs");

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
