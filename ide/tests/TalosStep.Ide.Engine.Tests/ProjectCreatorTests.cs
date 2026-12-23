using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Creation;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Host.Creation;
using TalosStep.Ide.Host.Processes;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Covers the new project dialog without Visual Studio.</summary>
[TestClass]
public sealed class ProjectCreatorTests
{
    private readonly TestFolder folder = new();

    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Cleanup() => folder.Dispose();

    [TestMethod]
    public async Task TheShippedTemplateCreatesTheProject()
    {
        ProjectCreator creator = new(new ToolRunner(), DotnetProgram.Current, ProjectCreator.ShippedPackage);

        NewProjectResult result = await creator.CreateAsync(
            Request("Folha.Testes", title: "-x \"Folha\" & $(a)", folder: folder.PathOf("new/deep")), TestContext.CancellationToken);

        Assert.IsEmpty(result.Problems, result.Output);
        Assert.AreEqual(folder.PathOf("new/deep/Folha.Testes/Folha.Testes.csproj"), result.ProjectFile);
        Assert.IsTrue(File.Exists(result.ProjectFile));
        Assert.IsTrue(File.Exists(result.FeatureFile));
        TalosStep.Settings settings = TalosStep.Settings.Read(File.ReadAllText(folder.PathOf("new/deep/Folha.Testes/talosstep.json")), _ => null);
        Assert.AreEqual((folder.PathOf("app.exe"), "-x \"Folha\" & $(a)", true, Recording.Off),
            (settings.Application, settings.MainWindow, settings.ScreenshotOnFailure, settings.Video));

        File.WriteAllText(folder.PathOf("new/deep/Folha.Testes/mine.txt"), "x");
        Assert.IsTrue(creator.Discard(result.ProjectFile!));
        CollectionAssert.AreEqual(
            new[] { folder.PathOf("new/deep/Folha.Testes/mine.txt") }, Directory.GetFiles(folder.PathOf("new"), "*", SearchOption.AllDirectories));
        Assert.IsFalse(creator.Discard(result.ProjectFile!));
    }

    [TestMethod]
    public async Task EveryWrongAnswerIsReportedTogether()
    {
        FakeTools tools = new();

        NewProjectResult result = await Creator(tools).CreateAsync(
            new NewProjectRequest { Name = "a b", Folder = "relative", Application = "x.exe", WindowTitle = " " }, TestContext.CancellationToken);

        CollectionAssert.AreEqual(
            new[] { NewProjectProblem.Name, NewProjectProblem.Folder, NewProjectProblem.Application, NewProjectProblem.WindowTitle }, result.Problems.ToArray());
        Assert.IsEmpty(tools.Commands);
    }

    [TestMethod]
    [DataRow("Payroll", true)]
    [DataRow("Folha.Testes_1", true)]
    [DataRow("Ação-UI", true)]
    [DataRow("", false)]
    [DataRow("1st", false)]
    [DataRow("a.", false)]
    [DataRow("a..b", false)]
    [DataRow("../a", false)]
    [DataRow("a\n", false)]
    [DataRow("con", false)]
    [DataRow("LPT1.x", false)]
    [DataRow("Console", true)]
    public void NamesMustWorkAsFolderAndNamespace(string name, bool isValid) =>
        Assert.AreEqual(isValid, !NewProjectRules.Check(Request(name)).Contains(NewProjectProblem.Name));

    [TestMethod]
    public void TheLongestNameIsAccepted()
    {
        Assert.IsEmpty(NewProjectRules.Check(Request(new string('a', 100))));
        CollectionAssert.AreEqual(new[] { NewProjectProblem.Name }, NewProjectRules.Check(Request(new string('a', 101))).ToArray());
    }

    [TestMethod]
    public void TheFolderOfTheProjectMustBeFree()
    {
        folder.Write("Used/x.txt", string.Empty);
        folder.Write("File", string.Empty);
        Directory.CreateDirectory(folder.PathOf("Empty"));

        Assert.AreEqual(NewProjectProblem.FolderInUse, NewProjectRules.Check(Request("Used")).Single());
        Assert.AreEqual(NewProjectProblem.FolderInUse, NewProjectRules.Check(Request("File")).Single());
        Assert.IsEmpty(NewProjectRules.Check(Request("Empty")));
        Assert.AreEqual(NewProjectProblem.Folder, NewProjectRules.Check(Request("A", folder: folder.PathOf("File"))).Single());
    }

    [TestMethod]
    public async Task OneProblemIsEnoughToWriteNothing()
    {
        folder.Write("Used/x.txt", "mine");
        FakeTools tools = new();

        NewProjectResult result = await Creator(tools).CreateAsync(Request("Used"), TestContext.CancellationToken);

        Assert.AreEqual(NewProjectProblem.FolderInUse, result.Problems.Single());
        Assert.IsEmpty(tools.Commands);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task AFailedCommandShowsItsOutputAndLeavesNothing(int failing)
    {
        FakeTools tools = new() { Run = (command, index) => index == failing ? 1 : 0 };

        NewProjectResult result = await Creator(tools).CreateAsync(Request("New"), TestContext.CancellationToken);

        Assert.AreEqual(NewProjectProblem.Template, result.Problems.Single());
        StringAssert.Contains(result.Output, "line " + failing);
        Assert.HasCount(failing + 1, tools.Commands);
        Assert.IsFalse(Directory.Exists(folder.PathOf("New")));
        Assert.IsFalse(Directory.Exists(tools.Commands[0].Folder));
    }

    [TestMethod]
    public async Task ADiskFailureRemovesOnlyTheNewFiles()
    {
        FakeTools tools = new()
        {
            Run = (command, index) =>
            {
                if (index == 1)
                {
                    Produce(command, "a.txt", "b/c.txt");

                    // Another program takes the place of one file after the check.
                    folder.Write("New/b/c.txt", "theirs");
                }

                return 0;
            },
        };

        NewProjectResult result = await Creator(tools).CreateAsync(Request("New"), TestContext.CancellationToken);

        Assert.AreEqual(NewProjectProblem.Disk, result.Problems.Single());
        Assert.IsFalse(Directory.Exists(tools.Commands[0].Folder));
        CollectionAssert.AreEqual(new[] { folder.PathOf("New/b/c.txt") }, Directory.GetFiles(folder.PathOf("New"), "*", SearchOption.AllDirectories));
        Assert.AreEqual("theirs", File.ReadAllText(folder.PathOf("New/b/c.txt")));
    }

    [TestMethod]
    public async Task CancelLeavesNothing()
    {
        using CancellationTokenSource source = new();
        FakeTools tools = new()
        {
            Run = (command, index) =>
            {
                if (index == 1)
                {
                    Produce(command, "a.txt");
                    source.Cancel();
                }

                return 0;
            },
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => Creator(tools).CreateAsync(Request("New"), source.Token));

        Assert.IsFalse(Directory.Exists(folder.PathOf("New")));
    }

    [TestMethod]
    public async Task TemporaryFilesThatAreHeldDoNotHideTheResult()
    {
        FakeTools tools = new()
        {
            Run = (command, index) =>
            {
                // The folder disappears, so the later removal fails.
                if (index == 1)
                {
                    Directory.Delete(command.Folder, recursive: true);
                }

                return index;
            },
        };

        NewProjectResult result = await Creator(tools).CreateAsync(Request("New"), TestContext.CancellationToken);

        Assert.AreEqual(NewProjectProblem.Template, result.Problems.Single());
    }

    [TestMethod]
    public async Task DiscardAcceptsThatTheUserAlreadyRemovedTheFolder()
    {
        FakeTools tools = new()
        {
            Run = (command, index) =>
            {
                if (index == 1)
                {
                    Produce(command, "New.csproj", "b/c.txt");
                }

                return 0;
            },
        };
        ProjectCreator creator = Creator(tools);
        NewProjectResult result = await creator.CreateAsync(Request("New"), TestContext.CancellationToken);
        Directory.Delete(folder.PathOf("New"), recursive: true);

        Assert.IsNull(result.FeatureFile);
        Assert.IsTrue(creator.Discard(result.ProjectFile!));
    }

    [TestMethod]
    public async Task TheRunnerGivesBothOutputsAndTheExitCode()
    {
        List<string> lines = [];

        int? good = await new ToolRunner().RunAsync(new ToolCommand(DotnetProgram.Current, ["--version"], folder.Root), lines.Add, TestContext.CancellationToken);
        int? bad = await new ToolRunner().RunAsync(new ToolCommand(DotnetProgram.Current, ["no such; command"], folder.Root), lines.Add, TestContext.CancellationToken);
        int? missing = await new ToolRunner().RunAsync(new ToolCommand(folder.PathOf("missing"), [], folder.Root), lines.Add, TestContext.CancellationToken);

        Assert.AreEqual((0, true, null), (good, bad > 0, missing));
        Assert.IsGreaterThan(1, lines.Count);
    }

    [TestMethod]
    public async Task CancelEndsTheCommand()
    {
        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        string program = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "ping.exe") : "/bin/sleep";
        string[] arguments = OperatingSystem.IsWindows() ? ["-n", "60", "127.0.0.1"] : ["60"];
        Stopwatch clock = Stopwatch.StartNew();
        Task<int?> running = new ToolRunner().RunAsync(new ToolCommand(program, arguments, folder.Root), _ => { }, source.Token);
        source.CancelAfter(100);

        await Assert.ThrowsAsync<OperationCanceledException>(() => running);

        Assert.IsLessThan(30, clock.Elapsed.TotalSeconds);
    }

    [TestMethod]
    [OSCondition(ConditionMode.Exclude, OperatingSystems.Windows)]
    public async Task CancelEndsWhatTheCommandStarted()
    {
        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        TaskCompletionSource<string> child = new();
        Task<int?> running = new ToolRunner().RunAsync(
            new ToolCommand("/bin/sh", ["-c", "sleep 60 & echo $!; wait"], folder.Root), line => child.TrySetResult(line), source.Token);
        int id = int.Parse(await child.Task, System.Globalization.CultureInfo.InvariantCulture);

        await source.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => running);
        Assert.IsTrue(TestFolder.HasEnded(id));
    }

    /// <summary>The input of this process belongs to the editor. A command that reads must find an end and not wait.</summary>
    [TestMethod]
    [OSCondition(ConditionMode.Exclude, OperatingSystems.Windows)]
    public async Task ACommandHasNoInput() => Assert.AreEqual(
        0,
        await new ToolRunner().RunAsync(new ToolCommand("/bin/cat", [], folder.Root), _ => { }, TestContext.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken));

    [TestMethod]
    public async Task ACanceledCommandNeverStarts() => await Assert.ThrowsAsync<OperationCanceledException>(
        () => new ToolRunner().RunAsync(new ToolCommand(folder.PathOf("missing"), [], folder.Root), _ => { }, new CancellationToken(true)));

    [TestMethod]
    public void CommandsShowNoWindow() => Assert.IsTrue(ToolRunner.CreateStartInfo(new ToolCommand("dotnet", [], folder.Root)).CreateNoWindow);

    [TestMethod]
    public void WindowTitlesAreOrderedAndUnique()
    {
        Queue<string?> titles = new(["b", "", "A", "b", null]);
        Process[] processes = [.. Enumerable.Range(0, 5).Select(_ => new Process())];

        IReadOnlyList<string> result = WindowTitles.Read(processes, _ => titles.Dequeue() ?? throw new InvalidOperationException());

        CollectionAssert.AreEqual(new[] { "A", "b" }, result.ToArray());
        Assert.IsNotNull(WindowTitles.Read());
    }

    private static ProjectCreator Creator(IToolRunner tools) => new(tools, "dotnet", "package.nupkg");

    private static void Produce(ToolCommand command, params string[] files)
    {
        string root = command.Arguments.Single(argument => argument.StartsWith("--output=", StringComparison.Ordinal))["--output=".Length..];
        foreach (string file in files)
        {
            string path = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file);
        }
    }

    private NewProjectRequest Request(string name, string title = "Main", string? folder = null) => new()
    {
        Name = name,
        Folder = folder ?? this.folder.Root,
        Application = this.folder.Write("app.exe", string.Empty),
        WindowTitle = title,
        ScreenshotOnFailure = true,
        SampleFeature = true,
    };

    private sealed class FakeTools : IToolRunner
    {
        public List<ToolCommand> Commands { get; } = [];

        public Func<ToolCommand, int, int?> Run { get; init; } = (_, _) => 0;

        public Task<int?> RunAsync(ToolCommand command, Action<string> write, CancellationToken cancellationToken)
        {
            Commands.Add(command);
            write("line " + (Commands.Count - 1));
            return Task.FromResult(Run(command, Commands.Count - 1));
        }
    }
}
