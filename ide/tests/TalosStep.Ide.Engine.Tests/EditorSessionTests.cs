using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Host.Lsp;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>What the client is told when files are opened, closed and changed on disk.</summary>
[TestClass]
public sealed class EditorSessionTests
{
    private const string Start = "Feature: F\n@A-1\nScenario: s\n";

    private readonly EditorProject project = new();
    private readonly StringWriter log = new();
    private EditorSession session;

    public EditorSessionTests() => session = Create(new StepMatcher(), FolderWatcher.Start);

    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Cleanup()
    {
        session.Dispose();
        project.Dispose();
    }

    [TestMethod]
    public async Task ClosingRemovesTheDiagnostics()
    {
        string suite = project.WriteSuite("Login", ".Define(\"a\", (w, s) => { })", ".Define(\"unused\", (w, s) => { })");
        string first = project.Write("Login.feature", Start + "Given a");
        string second = project.Write("Second.feature", "Feature: S\n@A-2\nScenario: s\nGiven a");
        session.Open(UriOf(first), 1, Start + "Given missing");
        session.Open(UriOf(second), 1, "Feature: S\n@A-1\nScenario: s\nGiven a");
        await WaitAsync(first, "TSG003", "TSG005");
        await WaitAsync(suite, "TSG009");

        session.Close(UriOf(first));
        PublishDiagnosticsParams closed = await WaitAsync(first);
        await WaitAsync(suite, "TSG009");
        session.Close(UriOf(second));
        await WaitAsync(second);
        await WaitAsync(suite);

        Assert.IsNull(closed.Version);
        Assert.IsNull(session.TextOf(UriOf(first)));
        Assert.AreEqual(string.Empty, log.ToString());
    }

    [TestMethod]
    public async Task DiagnosticsOfTheSourcesStayWhileAFeatureIsInvalid()
    {
        string suite = project.WriteSuite("Login", ".Define(\"a\", (w, s) => { })", ".Define(\"unused\", (w, s) => { })");
        string path = project.Write("Login.feature", Start + "Given a");
        session.Open(UriOf(path), 1, Start + "Given a");
        await WaitAsync(suite, "TSG009");

        session.Change(UriOf(path), 2, Start + "Given");
        await WaitAsync(path, "TSG001");
        Assert.IsFalse(session.Outbox.TryRead(out _));

        session.Change(UriOf(path), 3, Start + "Given unused");
        session.Save(UriOf(path));
        await WaitAsync(path);
        await WaitAsync(suite, "TSG009");
    }

    [TestMethod]
    public async Task ChangesOnDiskAreSeen()
    {
        string path = project.Write("Login.feature", Start + "Given a");
        session.Open(UriOf(path), 1, Start + "Given a");
        await WaitAsync(path, "TSG003");

        project.WriteSuite("Login", ".Define(\"a\", (w, s) => { })");
        await WaitAsync(path);
        string other = project.Write("New/Other.feature", Start + "Given a");
        await WaitAsync(path, "TSG005");
        File.Move(other, other + ".old");
        await WaitAsync(path);

        // The text of the editor wins.
        project.Write("Login.feature", "nothing");
        await Task.Delay(300, TestContext.CancellationToken);
        Assert.IsFalse(session.Outbox.TryRead(out _));
    }

    [TestMethod]
    public async Task FolderAndLostChangesReadTheProjectAgain()
    {
        Action lost = () => { };
        session.Dispose();
        session = Create(new StepMatcher(), (_, _, whenLost) =>
        {
            lost = whenLost;
            return Stream.Null;
        });
        string path = project.Write("Login.feature", Start + "Given a");
        session.Open(UriOf(path), 1, Start + "Given a");
        await WaitAsync(path, "TSG003");

        session.OnDiskChange(project.ProjectFile, Path.Combine(project.Folder.PathOf("P"), "Removed"), isListChange: true);
        await WaitAsync(path, "TSG003");
        string other = Path.GetDirectoryName(project.Write("New/Other.feature", Start + "Given a"))!;
        lost();
        await WaitAsync(path, "TSG003", "TSG005");
        Directory.Delete(other, recursive: true);
        session.OnDiskChange(project.ProjectFile, other, isListChange: true);
        await WaitAsync(path, "TSG003");
        session.OnDiskChange(project.ProjectFile, project.Folder.PathOf("P/image.png"), isListChange: true);
        session.OnDiskChange("/other/O.csproj", "/other/a.cs", isListChange: true);
        session.OnChangesLost("/other/O.csproj");
        await Task.Delay(200, TestContext.CancellationToken);

        Assert.IsFalse(session.Outbox.TryRead(out _));
    }

    [TestMethod]
    public async Task ANewFileOnDiskJoinsTheProject()
    {
        session.Dispose();
        session = Create(new StepMatcher(), (_, _, _) => Stream.Null);
        string path = project.Write("Login.feature", Start + "Given a");
        session.Open(UriOf(path), 1, Start + "Given a");
        await WaitAsync(path, "TSG003");

        session.OnDiskChange(project.ProjectFile, project.WriteSuite("Login", ".Define(\"a\", (w, s) => { })"), isListChange: true);

        await WaitAsync(path);
    }

    [TestMethod]
    public async Task ProjectCanStartToUseTalosStep()
    {
        project.Write("P.csproj", "<Project />");
        string path = project.Write("Login.feature", "nothing");
        session.Open(UriOf(path), 4, "nothing");
        Assert.IsNull(session.TextOf(UriOf(path)));

        project.Write("P.csproj", "<Project><ItemGroup><PackageReference Include=\"TalosStep\" /></ItemGroup></Project>");
        session.Save(UriOf(path));

        Assert.AreEqual(4, (await WaitAsync(path, "TSG001")).Version);
    }

    [TestMethod]
    public async Task FailureClearsTheDiagnosticsAndIsLoggedWithoutText()
    {
        string path = project.Write("Login.feature", Start + "Given a");
        session.Open(UriOf(path), 1, Start + "Given a");
        await WaitAsync(path, "TSG003");

        File.Delete(project.ProjectFile);
        session.OnChangesLost(project.ProjectFile);
        await WaitAsync(path);
        string? answer = await session.AskAsync(UriOf(path), (_, _) => "answer", TestContext.CancellationToken);

        Assert.IsNull(answer);
        StringAssert.Contains(log.ToString(), "The analysis failed: EngineException.");
        Assert.IsFalse(log.ToString().Contains("Login", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ARenameChangesTheListOfFiles()
    {
        List<(string, bool)> changes = [];
        string root = project.Folder.PathOf("P");
        using FolderWatcher folder = new(root, (path, isNew) => changes.Add((path, isNew)), () => { });
        FileSystemWatcher inner = (FileSystemWatcher)typeof(FolderWatcher)
            .GetField("watcher", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(folder)!;
        inner.EnableRaisingEvents = false;
        changes.Clear();

        typeof(FileSystemWatcher).GetMethod("OnRenamed", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(inner, [new RenamedEventArgs(WatcherChangeTypes.Renamed, root, "b.feature", "a.feature")]);

        typeof(FileSystemWatcher).GetMethod("OnChanged", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(inner, [new FileSystemEventArgs(WatcherChangeTypes.Changed, root, "c.feature")]);

        CollectionAssert.AreEqual(
            new[] { (Path.Combine(root, "a.feature"), true), (Path.Combine(root, "b.feature"), true), (Path.Combine(root, "c.feature"), false) }, changes);
    }

    /// <summary>Each system reports a new file in its own way, so the test raises the event itself.</summary>
    [TestMethod]
    [DataRow("OnCreated", WatcherChangeTypes.Created)]
    [DataRow("OnDeleted", WatcherChangeTypes.Deleted)]
    public void ANewOrLostFileChangesTheListOfFiles(string method, WatcherChangeTypes type)
    {
        List<(string, bool)> changes = [];
        string root = project.Folder.PathOf("P");
        using FolderWatcher folder = new(root, (path, isNew) => changes.Add((path, isNew)), () => { });
        FileSystemWatcher inner = (FileSystemWatcher)typeof(FolderWatcher)
            .GetField("watcher", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(folder)!;
        inner.EnableRaisingEvents = false;
        changes.Clear();

        typeof(FileSystemWatcher).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(inner, [new FileSystemEventArgs(type, root, "a.feature")]);

        Assert.AreEqual((Path.Combine(root, "a.feature"), true), changes.Single());
    }

    /// <summary>The system raises this when its buffer is full, which a test cannot cause reliably.</summary>
    [TestMethod]
    public void WatcherReportsLostChanges()
    {
        int lost = 0;
        using FolderWatcher folder = new(project.Folder.PathOf("P"), (_, _) => { }, () => lost++);
        FileSystemWatcher inner = (FileSystemWatcher)typeof(FolderWatcher)
            .GetField("watcher", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(folder)!;

        typeof(FileSystemWatcher).GetMethod("OnError", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(inner, [new ErrorEventArgs(new InternalBufferOverflowException())]);

        Assert.AreEqual(1, lost);
    }

    [TestMethod]
    public async Task FolderThatCannotBeWatchedStillWorks()
    {
        session.Dispose();
        session = Create(new StepMatcher(), (_, _, _) => throw new IOException("limit"));
        string path = project.Write("Login.feature", "nothing");

        session.Open(UriOf(path), 1, "nothing");
        await WaitAsync(path, "TSG001");
        session.Close(UriOf(path));
        await WaitAsync(path);
        session.Open(UriOf(path), 1, "nothing");
        await WaitAsync(path, "TSG001");

        StringAssert.Contains(log.ToString(), "IOException");
    }

    /// <summary>Nobody watches the folder of a project without an open file, so the next file reads everything again.</summary>
    [TestMethod]
    public async Task AProjectWithoutOpenFilesIsReadAgain()
    {
        session.Dispose();
        session = Create(new StepMatcher(), (_, _, _) => Stream.Null);
        string path = project.Write("Login.feature", Start + "Given a");
        session.Open(UriOf(path), 1, Start + "Given a");
        await WaitAsync(path, "TSG003");
        session.Close(UriOf(path));
        await WaitAsync(path);

        project.WriteSuite("Login", ".Define(\"a\", (w, s) => { })", ".Define(\"unused\", (w, s) => { })");
        session.Open(UriOf(path), 1, Start + "Given a");

        PublishDiagnosticsParams message = await session.Outbox.ReadAsync(TestContext.CancellationToken);
        Assert.IsFalse(message.Diagnostics.Any(item => item.Code == "TSG003"));
    }

    /// <summary>The text changes while the old one is analyzed, first between two files and then after the last one.</summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task OldResultIsNeverSent(int changeAt)
    {
        CallbackMatcher matcher = new();
        session.Dispose();
        session = Create(matcher, FolderWatcher.Start);
        string first = project.Write("Login.feature", Start + "Given a");
        string second = project.Write("Second.feature", "Feature: S\n@A-2\nScenario: s\nGiven a");
        int calls = 0;
        matcher.Called = () =>
        {
            if (++calls == changeAt)
            {
                session.Change(UriOf(first), 7, "nothing");
            }
        };

        session.Open(UriOf(first), 1, Start + "Given a");
        session.Open(UriOf(second), 1, "Feature: S\n@A-2\nScenario: s\nGiven a");
        PublishDiagnosticsParams message = await session.Outbox.ReadAsync(TestContext.CancellationToken);

        Assert.AreEqual((UriOf(first), 7, "TSG001"), (message.Uri, message.Version!.Value, message.Diagnostics.Single().Code));
    }

    [TestMethod]
    public async Task FeatureThatTheProjectExcludesHasNoAnswer()
    {
        string path = project.Write("bin/a.feature", "nothing");
        session.Open(UriOf(path), 1, "nothing");

        Assert.IsNull(await session.AskAsync(UriOf(path), (_, _) => "answer", TestContext.CancellationToken));
    }

    [TestMethod]
    [DataRow("a.feature", false, DiskChange.File)]
    [DataRow("Sub/a.CS", true, DiskChange.File)]
    [DataRow("Sub", true, DiskChange.Folder)]
    [DataRow("Gone", true, DiskChange.Folder)]
    [DataRow("With.dot", true, DiskChange.Folder)]
    [DataRow("Sub", false, DiskChange.None)]
    [DataRow("a.png", true, DiskChange.None)]
    [DataRow("bin/a.cs", true, DiskChange.None)]
    [DataRow(".git/a.cs", true, DiskChange.None)]
    public void ChangeOnDiskIsClassified(string name, bool isListChange, DiskChange expected)
    {
        Directory.CreateDirectory(project.Folder.PathOf("P/Sub"));
        Directory.CreateDirectory(project.Folder.PathOf("P/With.dot"));

        Assert.AreEqual(expected, ProjectLocator.Classify(project.ProjectFile, project.Folder.PathOf("P/" + name), isListChange));
    }

    [TestMethod]
    [DataRow("file:///p/a%20b.feature", "/p/a b.feature")]
    [DataRow("file:///p/a.FEATURE", "/p/a.FEATURE")]
    [DataRow("file:///p/a.cs", null)]
    [DataRow("untitled:a.feature", null)]
    [DataRow("a.feature", null)]
    public void AddressBecomesAPath(string uri, string? expected) =>
        Assert.AreEqual(expected is null ? null : Path.GetFullPath(expected), DocumentUris.ToFeaturePath(uri));

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    [DataRow("file:///c%3A/p/a.feature", @"c:\p\a.feature")]
    [DataRow("file://server/share/a.feature", @"\\server\share\a.feature")]
    public void WindowsAddressBecomesAPath(string uri, string expected) => Assert.AreEqual(expected, DocumentUris.ToFeaturePath(uri));

    private EditorSession Create(IStepMatcher matcher, Func<string, Action<string, bool>, Action, IDisposable> watch) =>
        new(AnalysisWorkspace.CreateDefault(), matcher, watch, TimeSpan.FromMilliseconds(30), TextWriter.Synchronized(log));

    private static string UriOf(string path) => DocumentUris.FromPath(path);

    /// <summary>Reads until the file has exactly these codes.</summary>
    private async Task<PublishDiagnosticsParams> WaitAsync(string path, params string[] codes)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            PublishDiagnosticsParams message = await session.Outbox.ReadAsync(timeout.Token);
            if (message.Uri == UriOf(path) && message.Diagnostics.Select(item => item.Code).Order().SequenceEqual(codes))
            {
                return message;
            }
        }
    }
}
