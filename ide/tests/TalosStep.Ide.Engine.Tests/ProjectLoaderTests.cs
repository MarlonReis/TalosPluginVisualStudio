using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Projects;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class ProjectLoaderTests
{
    private readonly TestFolder folder = new();
    private readonly FakeEvaluator evaluator = new();

    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Cleanup() => folder.Dispose();

    [TestMethod]
    public async Task UntrustedProjectIsOnlyListed()
    {
        string project = folder.Write("P.csproj", "not even XML");
        string source = folder.Write("Steps/A.cs", "");
        string feature = folder.Write("Features/A.FEATURE", "");
        foreach (string ignored in new[] { "bin/B.cs", "obj/C.cs", "Sub/Obj/D.cs", ".hidden/E.cs", "readme.md" })
        {
            folder.Write(ignored, "");
        }

        ProjectSources sources = await LoadAsync(project, isTrusted: false);

        Assert.IsTrue(sources.IsPartial);
        Assert.IsEmpty(evaluator.Calls);
        ProjectTarget target = sources.Targets.Single();
        CollectionAssert.AreEqual(new[] { source }, target.SourceFiles.ToArray());
        CollectionAssert.AreEqual(new[] { feature }, sources.FeatureFiles.ToArray());
        CollectionAssert.Contains(target.Symbols.ToArray(), "NET10_0_OR_GREATER");
    }

    [TestMethod]
    public async Task LinksAreNotFollowed()
    {
        string project = folder.Write("P/P.csproj", "");
        folder.Write("Outside/A.cs", "");
        Directory.CreateSymbolicLink(folder.PathOf("P/Link"), folder.PathOf("Outside"));

        ProjectSources sources = await LoadAsync(project, isTrusted: false);

        Assert.IsEmpty(sources.Targets.Single().SourceFiles);
    }

    [TestMethod]
    public async Task FailedEvaluationListsTheFolder()
    {
        string project = folder.Write("P.csproj", "");

        ProjectSources sources = await LoadAsync(project, isTrusted: true);

        Assert.IsTrue(sources.IsPartial);
        Assert.HasCount(1, evaluator.Calls);
    }

    [TestMethod]
    public async Task EvaluationSuppliesFilesSymbolsAndUsings()
    {
        string project = folder.PathOf("P.csproj");
        string linked = folder.PathOf("../Shared/bin/L.cs");
        evaluator.Add(project, null, "net10.0", items: new()
        {
            ["Compile"] = [Item(folder.PathOf("A.cs")), Item(Path.GetFullPath(linked)), Item(folder.PathOf("obj/G.cs")), Item(folder.PathOf("x.fs"))],
            ["None"] = [Item(folder.PathOf("a.feature")), Item(folder.PathOf("a.txt")), Item(folder.PathOf("bin/a.feature"))],
            ["Content"] = [Item(folder.PathOf("a.feature"))],
            ["Using"] =
            [
                new() { ["Identity"] = "System" },
                new() { ["Identity"] = "System.Math", ["Static"] = "true" },
                new() { ["Identity"] = "System.IO", ["Alias"] = "I" },
            ],
        }, constants: "TRACE; X");

        ProjectSources sources = await LoadAsync(project, isTrusted: true);

        Assert.IsFalse(sources.IsPartial);
        ProjectTarget target = sources.Targets.Single();
        Assert.IsTrue(target.AreUsingsCertain);
        CollectionAssert.AreEqual(new[] { folder.PathOf("A.cs"), Path.GetFullPath(linked) }, target.SourceFiles.ToArray());
        CollectionAssert.AreEqual(new[] { folder.PathOf("a.feature") }, sources.FeatureFiles.ToArray());
        CollectionAssert.AreEqual(new[] { "System", "static System.Math", "I = System.IO" }, target.GlobalUsings.ToArray());
        CollectionAssert.IsSubsetOf(new[] { "TRACE", "X", "NET10_0" }, target.Symbols.ToArray());
    }

    [TestMethod]
    public async Task EachTargetFrameworkIsEvaluated()
    {
        string project = folder.PathOf("P.csproj");
        evaluator.Add(project, null, "", "net10.0;net10.0;net8.0; ;x;y=1");
        evaluator.Add(project, "net10.0", "net10.0", items: new() { ["None"] = [Item(folder.PathOf("a.feature"))] });
        evaluator.Add(project, "net8.0", "net8.0", items: new() { ["None"] = [Item(folder.PathOf("a.feature")), Item(folder.PathOf("b.feature"))] });
        evaluator.Add(project, "x", "x");

        ProjectSources sources = await LoadAsync(project, isTrusted: true);

        CollectionAssert.AreEqual(new[] { "net10.0", "net8.0", "x" }, sources.Targets.Select(target => target.Framework).ToArray());
        Assert.HasCount(2, sources.FeatureFiles);
        Assert.IsFalse(evaluator.Calls.Any(call => call.EndsWith("y=1", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task FailureInOneTargetFrameworkListsTheFolder()
    {
        string project = folder.Write("P.csproj", "");
        evaluator.Add(project, null, "", "net10.0;net8.0");
        evaluator.Add(project, "net10.0", "net10.0");

        Assert.IsTrue((await LoadAsync(project, isTrusted: true)).IsPartial);
    }

    [TestMethod]
    public async Task ReferencedProjectsWithTalosStepAreRead()
    {
        string project = folder.PathOf("P/P.csproj");
        string Name(string name) => folder.PathOf($"{name}/{name}.csproj");
        Dictionary<string, List<Dictionary<string, string>>> Files(string name, params string[] references) => new()
        {
            ["Compile"] = [Item(folder.PathOf($"{name}/{name}.cs"))],
            ["ProjectReference"] = [.. references.Select(reference => Item(Name(reference)))],
            ["PackageReference"] = name == "Plain" ? [] : [new() { ["Identity"] = "TalosStep", ["Filename"] = "TalosStep" }],
        };
        var root = Files("P", "Shared", "Plain", "Missing", "Multi", "Other", "Broken", "TalosStep.Gherkin");
        root["ProjectReference"].Add(new(Item(Name("Tool"))) { ["ReferenceOutputAssembly"] = "false" });
        evaluator.Add(project, null, "net10.0", items: root);
        evaluator.Add(Name("Shared"), null, "net10.0", items: Files("Shared", "P", "Multi"));
        evaluator.Add(Name("Plain"), null, "net10.0", items: Files("Plain"));
        evaluator.Add(Name("Multi"), null, "", "net8.0;net10.0");
        evaluator.Add(Name("Multi"), "net10.0", "net10.0", items: Files("Multi"));
        evaluator.Add(Name("Other"), null, "", "net8.0;net9.0");
        evaluator.Add(Name("Other"), "net8.0", "net8.0", items: Files("Other"));
        evaluator.Add(Name("Broken"), null, "", "net8.0");

        ProjectSources sources = await LoadAsync(project, isTrusted: true);

        CollectionAssert.AreEquivalent(
            new[] { "P.cs", "Shared.cs", "Multi.cs", "Other.cs" },
            sources.Targets.Single().SourceFiles.Select(path => Path.GetFileName(path)).ToArray());
        Assert.IsFalse(evaluator.Calls.Any(call => call.Contains("Tool") || call.Contains("Gherkin")));
    }

    [TestMethod]
    public async Task PackageAssembliesComeFromTheAssetsFile()
    {
        string library = folder.Write("packages/lib/1.0.0/lib/net10.0/Lib.dll", "");
        string assets = folder.Write("obj/project.assets.json", JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["packageFolders"] = new Dictionary<string, object> { [folder.PathOf("packages")] = new { } },
            ["libraries"] = new Dictionary<string, object>
            {
                ["Lib/1.0.0"] = new { path = "lib/1.0.0" },
                ["Shared/1.0.0"] = new { path = "../Shared/Shared.csproj" },
            },
            ["targets"] = new Dictionary<string, object>
            {
                ["net10.0"] = new Dictionary<string, object>
                {
                    ["Lib/1.0.0"] = new { compile = new Dictionary<string, object> { ["lib/net10.0/Lib.dll"] = new { }, ["lib/net10.0/_._"] = new { } } },
                    ["Shared/1.0.0"] = new { compile = new Dictionary<string, object> { ["bin/placeholder/Shared.dll"] = new { } } },
                    ["Tool/1.0.0"] = new { type = "package" },
                },
            },
        }));
        string project = folder.PathOf("P.csproj");
        evaluator.Add(project, null, "net10.0", assets: assets);

        ProjectSources sources = await LoadAsync(project, isTrusted: true);

        CollectionAssert.AreEqual(new[] { library }, sources.Targets.Single().References.ToArray());
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("{}")]
    [DataRow("[]")]
    [DataRow("{\"packageFolders\":{},\"libraries\":{},\"targets\":{}}")]
    public void UnusableAssetsFileGivesNoReferences(string text) =>
        Assert.IsEmpty(PackageAssemblies.Read(folder.Write("project.assets.json", text), "net10.0"));

    [TestMethod]
    [DataRow("net10.0", "NET NET10_0 NET5_0_OR_GREATER NET6_0_OR_GREATER NET7_0_OR_GREATER NET8_0_OR_GREATER NET9_0_OR_GREATER NET10_0_OR_GREATER")]
    [DataRow("net5.0-windows", "NET NET5_0 NET5_0_OR_GREATER WINDOWS")]
    [DataRow("net48", "")]
    public void FrameworkSymbolsFollowTheSdk(string framework, string expected) =>
        Assert.AreEqual(expected, string.Join(' ', FrameworkSymbols.For(framework)));

    [TestMethod]
    [DataRow("/p/P.csproj", "/p/a/b.cs", true)]
    [DataRow("/p/P.csproj", "/p/a/bin/b.cs", false)]
    [DataRow("/p/P.csproj", "/q/b.cs", false)]
    public void ProjectFolderIsRecognized(string project, string path, bool expected) =>
        Assert.AreEqual(expected, ProjectPaths.IsInsideProject(Path.GetFullPath(project), Path.GetFullPath(path)));

    /// <summary>Uses the real <c>dotnet msbuild</c>. It only evaluates: no output or intermediate folder may appear.</summary>
    [TestMethod]
    public async Task RealEvaluationWritesNothing()
    {
        string project = folder.Write("P $(x) & 'y'.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFrameworks>net10.0;net8.0</TargetFrameworks><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
              <ItemGroup><Compile Remove="New.cs" Condition="'$(TargetFramework)' == 'net8.0'" /></ItemGroup>
            </Project>
            """);
        folder.Write("New.cs", "this is not C#");
        folder.Write("Old.cs", "");
        folder.Write("a.feature", "");

        ProjectSources sources = await new ProjectLoader().LoadAsync(project, true, TestContext.CancellationToken);

        Assert.IsFalse(sources.IsPartial);
        CollectionAssert.AreEqual(new[] { 2, 1 }, sources.Targets.Select(target => target.SourceFiles.Length).ToArray());
        CollectionAssert.Contains(sources.Targets[0].GlobalUsings.ToArray(), "System.Linq");
        Assert.HasCount(1, sources.FeatureFiles);
        Assert.IsEmpty(Directory.GetDirectories(folder.Root));
    }

    [TestMethod]
    public async Task InvalidProjectIsNotEvaluated() => Assert.IsNull(
        await Evaluator(DotnetProgram.Current).EvaluateAsync(folder.Write("P.csproj", "<Project"), null, TestContext.CancellationToken));

    [TestMethod]
    public async Task MissingProgramIsAFailedEvaluation() => Assert.IsNull(
        await Evaluator(folder.PathOf("missing")).EvaluateAsync(folder.Write("P.csproj", ""), null, TestContext.CancellationToken));

    [TestMethod]
    public async Task OutputThatIsNotJsonIsAFailedEvaluation()
    {
        string program = OperatingSystem.IsWindows() ? folder.Write("echo.cmd", "@echo text") : "/bin/echo";

        Assert.IsNull(await Evaluator(program).EvaluateAsync(folder.Write("P.csproj", ""), null, TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task SlowEvaluationIsAbandoned()
    {
        DotnetEvaluator slow = new(DotnetProgram.Current, TimeSpan.FromMilliseconds(1));

        Assert.IsNull(await slow.EvaluateAsync(folder.Write("P.csproj", "<Project />"), null, TestContext.CancellationToken));
    }

    /// <summary>The program starts others, such as the nodes of a build.</summary>
    [TestMethod]
    [OSCondition(ConditionMode.Exclude, OperatingSystems.Windows)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task AnAbandonedEvaluationLeavesNoProcess()
    {
        string program = folder.Write("tree.sh", "#!/bin/sh\nsleep 60 &\necho $! > \"$0.id\"\nwait\n");
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using CancellationTokenSource source = new();
        Task<JsonElement?> evaluation = Evaluator(program).EvaluateAsync(folder.Write("P.csproj", ""), null, source.Token);
        string id = string.Empty;
        while (!id.EndsWith('\n'))
        {
            await Task.Delay(20, TestContext.CancellationToken);
            id = File.Exists(program + ".id") ? File.ReadAllText(program + ".id") : string.Empty;
        }

        await source.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => evaluation);

        Assert.IsTrue(TestFolder.HasEnded(int.Parse(id, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [TestMethod]
    public void AnEvaluationShowsNoWindowAndReadsNothing()
    {
        System.Diagnostics.ProcessStartInfo start = Evaluator("dotnet").CreateStartInfo(folder.PathOf("P.csproj"), null);

        Assert.IsTrue(start.CreateNoWindow);
        Assert.IsTrue(start.RedirectStandardInput);
    }

    [TestMethod]
    public void AReadOfTheFolderCanBeCanceled()
    {
        folder.Write("A.cs", "class A { }");

        Assert.Throws<OperationCanceledException>(() => FolderProjectReader.Read(folder.Write("P.csproj", ""), new CancellationToken(true)));
    }

    [TestMethod]
    public async Task CancellationEndsTheEvaluation()
    {
        using CancellationTokenSource source = new();
        Task<JsonElement?> evaluation = Evaluator(DotnetProgram.Current)
            .EvaluateAsync(folder.Write("P.csproj", "<Project />"), null, source.Token);

        await source.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => evaluation);
    }

    private static DotnetEvaluator Evaluator(string program) => new(program, TimeSpan.FromSeconds(50));

    private static Dictionary<string, string> Item(string path) => new()
    {
        ["Identity"] = path,
        ["FullPath"] = path,
        ["Filename"] = Path.GetFileNameWithoutExtension(path),
    };

    private Task<ProjectSources> LoadAsync(string project, bool isTrusted) =>
        new ProjectLoader(evaluator).LoadAsync(project, isTrusted, TestContext.CancellationToken);

    /// <summary>One folder without permission does not hide the rest of the project.</summary>
    [TestMethod]
    [OSCondition(ConditionMode.Exclude, OperatingSystems.Windows)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void AClosedFolderIsSkipped()
    {
        string source = folder.Write("A.cs", "class A { }");
        string closed = Path.GetDirectoryName(folder.Write("closed/B.cs", "class B { }"))!;
        UnixFileMode mode = File.GetUnixFileMode(closed);
        File.SetUnixFileMode(closed, UnixFileMode.None);
        try
        {
            CollectionAssert.AreEqual(
                new[] { source }, FolderProjectReader.Read(folder.Write("P.csproj", ""), TestContext.CancellationToken).Targets.Single().SourceFiles.ToArray());
        }
        finally
        {
            File.SetUnixFileMode(closed, mode);
        }
    }

    private sealed class FakeEvaluator : IMsBuildEvaluator
    {
        private readonly Dictionary<(string, string?), JsonElement> projects = [];

        public List<string> Calls { get; } = [];

        public void Add(
            string project,
            string? framework,
            string targetFramework,
            string targetFrameworks = "",
            Dictionary<string, List<Dictionary<string, string>>>? items = null,
            string constants = "",
            string assets = "") => projects.Add((project, framework), JsonSerializer.SerializeToElement(new
            {
                Properties = new
                {
                    TargetFramework = targetFramework,
                    TargetFrameworks = targetFrameworks,
                    DefineConstants = constants,
                    ProjectAssetsFile = assets,
                },
                Items = items ?? [],
            }));

        public Task<JsonElement?> EvaluateAsync(string projectFile, string? framework, CancellationToken cancellationToken)
        {
            Calls.Add($"{projectFile}|{framework}");
            return Task.FromResult(projects.TryGetValue((projectFile, framework), out JsonElement found) ? found : (JsonElement?)null);
        }
    }
}
