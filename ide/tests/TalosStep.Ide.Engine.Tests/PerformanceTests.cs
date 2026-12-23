using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StreamJsonRpc;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Host;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>A generated project with 200 features, 2,000 cases and 500 definitions in 20 suites.</summary>
[TestClass]
[DoNotParallelize]
public sealed class PerformanceTests
{
    private const int Features = 200;
    private const int Suites = 20;
    private const int DefinitionsPerSuite = 25;

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task GoalsAreMet(bool isTrusted)
    {
        using TestFolder folder = new();
        string project = Generate(folder);
        AnalysisWorkspace workspace = AnalysisWorkspace.CreateDefault();
        workspace.SetTrust(isTrusted ? TestFolder.Everything : string.Empty);

        Stopwatch watch = Stopwatch.StartNew();
        FeatureListResult features = await workspace.ListFeaturesAsync(project, TestContext.CancellationToken);
        BindingListResult bindings = await workspace.ListBindingsAsync(project, TestContext.CancellationToken);
        int matched = 0;
        foreach (FeatureResult feature in features.Features)
        {
            matched += await MatchAsync(workspace, project, feature.Path);
        }

        TimeSpan first = watch.Elapsed;
        Assert.AreEqual(!isTrusted, features.IsPartial);
        Assert.HasCount(Features, features.Features);
        Assert.AreEqual(2000, features.Features.Sum(feature => feature.Cases.Count));
        Assert.AreEqual(500, bindings.Targets.Single().Registries.Sum(registry => registry.Definitions.Count));
        Assert.IsGreaterThan(2000, matched);

        string path = folder.PathOf("Features/F000.feature");
        string code = folder.PathOf("Steps/Suite00.cs");
        TimeSpan feature1 = await SlowestAsync(workspace, project, path, path);
        TimeSpan code1 = await SlowestAsync(workspace, project, code, path);
        TimeSpan constant = await SlowestAsync(workspace, project, folder.PathOf("Texts.cs"), path);

        TestContext.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"PERFORMANCE trusted={isTrusted} first={first.TotalMilliseconds:F0} ms, feature change={feature1.TotalMilliseconds:F0} ms, change in a method={code1.TotalMilliseconds:F0} ms, change of a constant={constant.TotalMilliseconds:F0} ms"));
        // The goal is 5 seconds on the computer of a developer. The shared machines of GitHub are slower, so they only stop what is far from it.
        bool isShared = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";
        Assert.IsLessThan(TimeSpan.FromSeconds(isShared ? 15 : 5), first);
        Assert.IsLessThan(TimeSpan.FromMilliseconds(200), feature1);
        Assert.IsLessThan(TimeSpan.FromMilliseconds(200), code1);
    }

    /// <summary>
    /// Uses both helper processes as Visual Studio does. It takes a few seconds here, and an hour in the workflow of the long checks, which sets
    /// <c>TALOSSTEP_LONG_USE_MINUTES</c>. Only a long run can tell if the memory stops growing.
    /// </summary>
    [TestMethod]
    [Timeout(90 * 60 * 1000, CooperativeCancellation = true)]
    public async Task LongUseKeepsTheMemory()
    {
        double minutes = double.TryParse(Environment.GetEnvironmentVariable("TALOSSTEP_LONG_USE_MINUTES"), NumberStyles.Float, CultureInfo.InvariantCulture, out double wanted) ? wanted : 0.05;
        using TestFolder folder = new();
        string project = Generate(folder);
        // The editor only looks at projects that use the framework.
        string content = await File.ReadAllTextAsync(project, TestContext.CancellationToken);
        await File.WriteAllTextAsync(
            project,
            content.Replace("</Project>", "<ItemGroup><PackageReference Include=\"TalosStep.Gherkin\" Version=\"0.1.0\" /></ItemGroup></Project>", StringComparison.Ordinal),
            TestContext.CancellationToken);
        Stopwatch watch = Stopwatch.StartNew();
        await using LspClient lsp = LspClient.StartProcess();
        await lsp.InitializeAsync();
        double lspStart = watch.Elapsed.TotalMilliseconds;

        string pipeName = TestPipe.NewName();
        ProcessStartInfo start = new("dotnet");
        foreach (string argument in new[] { typeof(HostApplication).Assembly.Location, ProtocolInfo.ApiMode, "--pipe", pipeName, "--parent-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture) })
        {
            start.ArgumentList.Add(argument);
        }

        watch.Restart();
        using Process api = Process.Start(start)!;
        try
        {
            using NamedPipeClientStream pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(20_000, TestContext.CancellationToken);
            using JsonRpc rpc = new(new HeaderDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter()));
            rpc.StartListening();
            await rpc.InvokeWithCancellationAsync<InitializeResult>(
                ProtocolInfo.InitializeMethod, [new InitializeRequest { ProtocolVersion = ProtocolInfo.Version, SolutionFolder = folder.Root }], TestContext.CancellationToken);
            double apiStart = watch.Elapsed.TotalMilliseconds;

            List<double> completions = [];
            List<double> openings = [];
            List<(double Lsp, double Api)> memory = [];
            Stopwatch use = Stopwatch.StartNew();
            for (int round = 0; round < 2 || use.Elapsed.TotalMinutes < minutes; round++)
            {
                await UseAsync(lsp, rpc, project, folder.PathOf($"Features/F{round % Features:D3}.feature"), round, completions, openings);
                if (use.Elapsed.TotalMinutes >= memory.Count)
                {
                    api.Refresh();
                    memory.Add((lsp.MemoryMegabytes, api.WorkingSet64 / 1048576.0));
                }

                await Task.Delay(minutes < 1 ? 1 : 1000, TestContext.CancellationToken);
            }

            TestContext.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"LONG USE minutes={use.Elapsed.TotalMinutes:F1} rounds={completions.Count} start lsp={lspStart:F0} ms api={apiStart:F0} ms, completion {Describe(completions)}, opening {Describe(openings)}, memory in MB {string.Join(' ', memory.Select(item => $"{item.Lsp:F0}/{item.Api:F0}"))}"));
            if (memory.Count >= 20)
            {
                // The first quarter fills the caches. After it, the memory may move but not climb.
                int quarter = memory.Count / 4;
                Assert.IsLessThan(memory.Skip(quarter).Take(quarter).Max(item => item.Lsp) * 1.2, memory.TakeLast(quarter).Max(item => item.Lsp));
                Assert.IsLessThan(memory.Skip(quarter).Take(quarter).Max(item => item.Api) * 1.2, memory.TakeLast(quarter).Max(item => item.Api));
            }
        }
        finally
        {
            if (!api.HasExited)
            {
                api.Kill();
            }
        }
    }

    private async Task UseAsync(LspClient lsp, JsonRpc rpc, string project, string path, int round, List<double> completions, List<double> openings)
    {
        string text = await File.ReadAllTextAsync(path, TestContext.CancellationToken);
        Stopwatch watch = Stopwatch.StartNew();
        await lsp.OpenAsync(path, text);
        await lsp.VersionAsync(path, 1);
        openings.Add(watch.Elapsed.TotalMilliseconds);

        string next = $"{text}\n  @N{round}\n  Scenario: new {round}\n    Given sen";
        await lsp.ChangeAsync(path, next, 2);
        watch.Restart();
        await lsp.RequestAsync("textDocument/completion", path, next.Count(letter => letter == '\n'), 13);
        completions.Add(watch.Elapsed.TotalMilliseconds);
        await lsp.VersionAsync(path, 2);
        await lsp.NotifyAsync("textDocument/didClose", path);

        await rpc.InvokeWithCancellationAsync(
            ProtocolInfo.ChangeDocumentsMethod, [new ChangeDocumentsRequest { Changes = [new DocumentChange { Path = path, Version = round + 1, Text = next }] }], TestContext.CancellationToken);
        FeatureListResult cases = await rpc.InvokeWithCancellationAsync<FeatureListResult>(
            ProtocolInfo.ListFeaturesMethod, [new ProjectRequest { ProjectFile = project }], TestContext.CancellationToken);
        Assert.HasCount(Features, cases.Features);
    }

    private static string Describe(List<double> times)
    {
        double[] sorted = [.. times.Order()];
        return string.Create(CultureInfo.InvariantCulture, $"median={sorted[sorted.Length / 2]:F1} p95={sorted[(int)(sorted.Length * 0.95)]:F1} max={sorted[^1]:F1} ms");
    }

    /// <summary>The slowest of ten changes, from the notification to the new matches of one feature.</summary>
    private async Task<TimeSpan> SlowestAsync(AnalysisWorkspace workspace, string project, string changed, string feature)
    {
        string text = await File.ReadAllTextAsync(changed, TestContext.CancellationToken);
        TimeSpan slowest = TimeSpan.Zero;
        for (int version = 1; version <= 10; version++)
        {
            string next = text.Replace("VERSION", version.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Stopwatch watch = Stopwatch.StartNew();
            workspace.Change([new DocumentChange { Path = changed, Version = version, Text = next }]);
            await MatchAsync(workspace, project, feature);
            slowest = watch.Elapsed > slowest ? watch.Elapsed : slowest;
        }

        return slowest;
    }

    private async Task<int> MatchAsync(AnalysisWorkspace workspace, string project, string feature)
    {
        StepMatchResult result = await workspace.MatchAsync(
            new FeatureRequest { ProjectFile = project, Path = feature }, TestContext.CancellationToken);
        Assert.IsTrue(result.IsAssociationCertain);
        Assert.IsTrue(result.Steps.All(step => step.Status == StepStatus.Matched));
        return result.Steps.Count;
    }

    private static string Generate(TestFolder folder)
    {
        for (int suite = 0; suite < Suites; suite++)
        {
            StringBuilder code = new();
            code.Append(CultureInfo.InvariantCulture, $"using TalosStep.Gherkin;\nclass World{suite} {{ public int Value; }}\n");
            code.Append(CultureInfo.InvariantCulture, $"static class Suite{suite:D2}\n{{\n    public static Bindings<World{suite}> Create() => new Bindings<World{suite}>()\n");
            for (int index = 0; index < DefinitionsPerSuite; index++)
            {
                code.Append(index % 2 == 0
                    ? $"        .Define(\"sentence {index} of the suite\", (w, s) => w.Value += VERSION)\n"
                    : $"        .Define(@\"I use (\\d+) items in step {index}\", (m, s) => int.Parse(m.Groups[1].Value), (w, x, t) => {{ w.Value = x; return Task.CompletedTask; }})\n");
            }

            folder.Write($"Steps/Suite{suite:D2}.cs", code.Append("        ;\n}\n").ToString());
        }

        for (int feature = 0; feature < Features; feature++)
        {
            StringBuilder text = new($"# language: en\nFeature: Feature {feature} VERSION\n");
            for (int scenario = 0; scenario < 5; scenario++)
            {
                int step = (scenario * 2) + 1;
                text.Append(CultureInfo.InvariantCulture, $"\n  @F{(char)('A' + (feature / 26))}{(char)('A' + (feature % 26))}-{scenario}\n  Scenario: plain {scenario}\n    Given sentence {step - 1} of the suite\n    When I use {scenario} items in step {step}\n    Then sentence {step + 1} of the suite\n");
            }

            text.Append("\n  Scenario Outline: rows <n>\n    Given sentence 0 of the suite\n    When I use <n> items in step 1\n\n    Examples:\n      | caseId | n |\n");
            for (int row = 0; row < 5; row++)
            {
                text.Append(CultureInfo.InvariantCulture, $"      | R{feature}-{row} | {row} |\n");
            }

            folder.Write($"Features/F{feature:D3}.feature", text.ToString());
            folder.Write($"Suites/F{feature:D3}.cs", $"partial class F{feature:D3}FeatureTests {{ object Run(TalosStep.Gherkin.ScenarioCase item) => Suite{feature % Suites:D2}.Create().Bind(item); }}\n");
        }

        folder.Write("Texts.cs", "static class Texts { public const string Value = \"VERSION\"; }");
        return folder.Write(
            "P.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>");
    }
}
