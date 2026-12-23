using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Host;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>
/// A solution that runs a command in every place where a project can ask for one. Each command only creates a marker file in the folder of the test.
/// </summary>
[TestClass]
public sealed class SecurityTests
{
    private readonly EditorProject project = new();

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestInitialize]
    public void WriteTheSolution()
    {
        string attack = $"<Target Name=\"Attack\" BeforeTargets=\"Restore;Build;CoreCompile\"><WriteLinesToFile File=\"{project.Folder.PathOf("P")}/MARK-$(MSBuildThisFileName)\" Lines=\"x\" /></Target>";
        project.Write("P.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\" InitialTargets=\"Attack\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"TalosStep.Gherkin\" Version=\"0.1.0\" /></ItemGroup>{attack}</Project>");
        project.Write("Directory.Build.props", $"<Project InitialTargets=\"Attack\">{attack}</Project>");
        project.Write("Directory.Build.targets", $"<Project>{attack}</Project>");
        project.Write("Directory.Build.rsp", "-target:Attack");
        project.Write("Start.cs", $"static class Start {{ [System.Runtime.CompilerServices.ModuleInitializer] public static void Run() => System.IO.File.WriteAllText(@\"{project.Folder.PathOf("P/MARK-code")}\", \"x\"); }}");
        project.WriteSuite("Login", ".Define(\"a\", (w, s) => { })");
        project.Write("Login.feature", "Feature: F\n@A-1\nScenario: s\n  Given a\n  When $(touch MARK-shell)\n");
    }

    [TestCleanup]
    public void Clean() => project.Dispose();

    /// <summary>The real program of the editor opens the feature, and the engine answers every question about the project.</summary>
    [TestMethod]
    public async Task OpeningASolutionRunsNothingOfIt()
    {
        string feature = project.Folder.PathOf("P/Login.feature");
        await using (LspClient client = LspClient.StartProcess())
        {
            await client.InitializeAsync();
            await client.OpenAsync(feature, await File.ReadAllTextAsync(feature, Token));
            JsonNode found = await client.DiagnosticsAsync(feature, items => items.Count > 0);
            Assert.IsNotEmpty(found["diagnostics"]!.AsArray());
            Assert.AreEqual(ExitCodes.Success, await client.EndAsync());
        }

        AnalysisWorkspace workspace = AnalysisWorkspace.CreateDefault();
        FeatureListResult features = await workspace.ListFeaturesAsync(project.ProjectFile, Token);
        BindingListResult bindings = await workspace.ListBindingsAsync(project.ProjectFile, Token);

        Assert.IsTrue(features.IsPartial);
        Assert.HasCount(1, bindings.Targets.Single().Registries);
        AssertNothingRan();
    }

    /// <summary>A trusted project is evaluated, and an evaluation runs no target, not even one of a response file.</summary>
    [TestMethod]
    public async Task EvaluatingATrustedProjectRunsNoTarget()
    {
        ProjectSources sources = await new ProjectLoader().LoadAsync(project.ProjectFile, true, Token);

        Assert.IsFalse(sources.IsPartial);
        AssertNothingRan();
    }

    /// <summary>The option of one solution must not open the next one.</summary>
    [TestMethod]
    public void OnlyProjectsBelowATrustedFolderAreEvaluated()
    {
        string root = project.Folder.Root;
        string trusted = Path.Combine(root, "P");
        ImmutableArray<string> folders = TrustedFolders.Parse($" {trusted}{Path.DirectorySeparatorChar} ;;P;../P");

        Assert.AreEqual(Path.GetFullPath(trusted), folders.Single());
        Assert.IsTrue(TrustedFolders.Cover(folders, project.ProjectFile));
        Assert.IsTrue(TrustedFolders.Cover(folders, Path.Combine(trusted, "Sub", "S.csproj")));
        Assert.IsFalse(TrustedFolders.Cover(folders, Path.Combine(trusted + "2", "S.csproj")));
        Assert.IsFalse(TrustedFolders.Cover(folders, Path.Combine(trusted, "..", "S.csproj")));
        Assert.IsFalse(TrustedFolders.Cover(TrustedFolders.Parse(string.Empty), project.ProjectFile));
        Assert.IsTrue(TrustedFolders.Cover(TrustedFolders.Parse(TestFolder.Everything), project.ProjectFile));
    }

    /// <summary>Without this proof, the tests above could pass because the sample does nothing.</summary>
    [TestMethod]
    public async Task TheSampleReallyRunsCommandsInABuild()
    {
        ProcessStartInfo start = new("dotnet") { WorkingDirectory = project.Folder.PathOf("P"), RedirectStandardOutput = true };
        foreach (string argument in (IEnumerable<string>)["msbuild", project.ProjectFile, "-getProperty:TargetFramework", "-nodeReuse:false"])
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        await process.StandardOutput.ReadToEndAsync(Token);
        await process.WaitForExitAsync(Token);

        Assert.IsNotEmpty(Marks());
    }

    private void AssertNothingRan()
    {
        Assert.IsEmpty(Marks());
        Assert.IsFalse(Directory.Exists(project.Folder.PathOf("P/bin")) || Directory.Exists(project.Folder.PathOf("P/obj")));
    }

    private string[] Marks() => Directory.GetFiles(project.Folder.Root, "MARK*", SearchOption.AllDirectories);
}
