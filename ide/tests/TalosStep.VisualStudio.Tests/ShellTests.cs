#pragma warning disable VSEXTPREVIEW_LSP, VSEXTPREVIEW_CODELENS // The extension uses these previews. docs/architecture.md records the risk.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Resources;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.Editor;
using Microsoft.VisualStudio.Extensibility.ToolWindows;
using Microsoft.VisualStudio.Extensibility.UI;
using Microsoft.VisualStudio.RpcContracts.Editor;
using Microsoft.VisualStudio.RpcContracts.Notifications;
using Microsoft.VisualStudio.RpcContracts.OpenDocument;
using Microsoft.VisualStudio.RpcContracts.RemoteUI;
using Microsoft.VisualStudio.RpcContracts.UnifiedSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.About;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.InProc;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Tests;

/// <summary>The commands, windows and services of the extension, with a simulated Visual Studio behind the real API.</summary>
[TestClass]
public sealed class ShellTests
{
    private static readonly string Feature = FakeStudio.PathOf("Audit.feature");
    private static readonly string Project = FakeStudio.PathOf("App.Tests.csproj");
    private readonly CultureInfo language = CultureInfo.CurrentUICulture;
    private readonly FakeStudio studio = new();

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    private ShellActions Shell => studio.Get<ShellActions>();

    [TestInitialize]
    public void Prepare()
    {
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        studio.UseTalosStep();
    }

    [TestCleanup]
    public async Task Restore()
    {
        CultureInfo.CurrentUICulture = language;
        await studio.DisposeAsync();
    }

    [TestMethod]
    public async Task EveryPartOfTheExtensionCanBeCreatedAndNamesTextsThatExist()
    {
        string folder = typeof(ShellTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "InProcFolder").Value!;
        Dictionary<string, string> texts = JsonSerializer.Deserialize<Dictionary<string, string>>(
            await File.ReadAllTextAsync(Path.Combine(folder, ".vsextension", "string-resources.json"), Token))!;
        List<string> names = [Menus.TalosStepMenu.DisplayName, Menus.TalosStepToolbar.DisplayName];
        int windows = 0;
        foreach (Type type in typeof(ExtensionEntrypoint).Assembly.GetTypes().Where(type => !type.IsAbstract && type.Namespace == "TalosStep.VisualStudio.Shell"))
        {
            if (type.IsSubclassOf(typeof(Command)))
            {
                names.Add(((Command)studio.Create(type)).CommandConfiguration.DisplayName);
            }
            else if (type.IsSubclassOf(typeof(ToolWindow)))
            {
                windows++;
                ToolWindow window = (ToolWindow)studio.Create(type);
                Assert.IsFalse(string.IsNullOrEmpty(window.Title), type.Name);
                Assert.AreEqual(ToolWindowPlacement.DocumentWell, window.ToolWindowConfiguration.Placement, type.Name);
                using IRemoteUserControl content = await window.GetContentAsync(Token);
                StringAssert.Contains(await ((RemoteUserControl)content).GetXamlAsync(Token), "<DataTemplate", type.Name);
            }
            else if (type.IsSubclassOf(typeof(ExtensionPart)))
            {
                object part = studio.Create(type);
                if (part is ITextViewExtension editor)
                {
                    Assert.IsNotEmpty(editor.TextViewExtensionConfiguration.AppliesTo!, type.Name);
                    Assert.IsFalse(editor.TextViewExtensionConfiguration.AppliesTo!.Any(filter => filter.RelativePath), type.Name);
                }

                if (part is ICodeLensProvider lens)
                {
                    names.Add(lens.CodeLensProviderConfiguration.DisplayName);
                }

                if (part is GherkinLanguageServer server)
                {
                    names.Add(server.LanguageServerProviderConfiguration.DisplayName);
                    server.Dispose();
                }
            }
        }

        Assert.AreEqual(7, windows);
        Assert.HasCount(26, names);
        foreach (string name in names)
        {
            Assert.IsTrue(texts.ContainsKey(name.Trim('%')), name);
        }

        Assert.HasCount(21, Menus.TalosStepMenu.Children!);
        Assert.HasCount(8, Menus.TalosStepToolbar.Children!);
        CollectionAssert.AreEqual(new[] { ".feature" }, GherkinLanguageServer.GherkinDocumentType.FileExtensions);
    }

    /// <summary>The Visual Studio tools write this code from the attributes. A part without its attribute would be missing here.</summary>
    [TestMethod]
    public async Task EveryCommandAndWindowIsRegistered()
    {
        await using FakeStudio studio = new();
        Assembly extension = typeof(ExtensionEntrypoint).Assembly;
        using ExtensionEntrypoint entrypoint = new();
        ExtensionEntrypointCommandSet factory = new(studio.Services);
        using CommandSet commands = studio.Within(() => new CommandSet(studio.Extensibility, entrypoint, studio.Services, factory));
        await studio.Within(() => factory.InitializeCommandsAsync(commands));
        foreach (Type type in extension.GetTypes().Where(type => type.IsSubclassOf(typeof(Command)) && !type.IsAbstract))
        {
            Assert.IsNotNull(commands[type.FullName!], type.Name);
        }

        using GeneratedToolWindowProvider provider = studio.Within(() => new GeneratedToolWindowProvider(entrypoint, studio.Extensibility, studio.Services, studio.Get<TraceSource>()));
        foreach (Type type in extension.GetTypes().Where(type => type.IsSubclassOf(typeof(ToolWindow))))
        {
            Assert.IsFalse(string.IsNullOrEmpty(await studio.Within(() => provider.GetTitleAsync(type.FullName!, TestContext.CancellationToken))), type.Name);
        }
    }

    [TestMethod]
    public void TheEntryPointDescribesTheExtension()
    {
        ExtensionEntrypoint entrypoint = new();

        Assert.AreEqual("TalosStep", entrypoint.ExtensionConfiguration.Metadata!.DisplayName);
        object? manager = typeof(ExtensionEntrypoint).GetProperty("ResourceManager", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(entrypoint);
        Assert.AreSame(Strings.Manager, (ResourceManager)manager!);
    }

    [TestMethod]
    public async Task TheRealServicesWorkTogether()
    {
        FakeSession session = new();
        await using FakeStudio real = new(services => services.AddSingleton<IHostLauncher>(new FakeLauncher((_, _) => Task.FromResult<IHostSession>(session))), isReal: true);
        real.UseTalosStep();
        real.Settings[EditorOptions.TrustedSetting] = (SettingValueType.String, "\"/trusted\"");
        real.Answers["IVisualStudioInfoService.GetVersionAsync"] = _ => "17.14.9";

        PromptContent content = await real.Get<AboutService>().DescribeAsync(Token);

        StringAssert.Contains(content.Text, "17.14.9");
        StringAssert.Contains(content.Text, "1.0.0 (.NET 10.0.1)");
        Assert.AreEqual("/trusted", session.TrustedFolders);
        Assert.IsNotNull(real.Get<InspectorHost>().Connection);
        Assert.IsNotNull(real.Get<EditorServer>());
        Assert.AreSame(real.Get<OutputLog>(), real.Get<IRunOutput>());
        Assert.AreSame(real.Get<ShellActions>(), real.Get<IShell>());
        Assert.IsNotNull(real.Get<IRunSupport>());
        await using FakeStudio original = new(isReal: true);
        Assert.IsInstanceOfType<ProcessHostLauncher>(original.Get<IHostLauncher>());
        Assert.IsNotNull(original.Get<IDotnetCommand>());
    }

    [TestMethod]
    public async Task TheVersionOfVisualStudioCanBeMissing()
    {
        Assert.IsNull(await studio.Get<VisualStudioVersionReader>().ReadAsync(Token));
        studio.Missing.Add(typeof(IVisualStudioInfoService));
        Assert.IsNull(await studio.Get<VisualStudioVersionReader>().ReadAsync(Token));
    }

    [TestMethod]
    public async Task PromptsReturnWhatTheUserChose()
    {
        await Shell.TellAsync("told", Token);
        Assert.IsFalse(await Shell.AskAsync("closed", "yes", "no", Token));
        studio.Choices.Enqueue("yes");
        Assert.IsTrue(await Shell.AskAsync("asked", "yes", "no", Token));
        studio.Choices.Enqueue("no");
        Assert.IsFalse(await Shell.AskAsync("asked", "yes", "no", Token));
        studio.Choices.Enqueue("a");
        Assert.AreEqual("a", await Shell.ChooseAsync("list", ["a", "b"], Token));
        studio.Choices.Enqueue("b");
        Assert.AreEqual("b", await Shell.ChooseAsync("list", ["a", "b"], Token));
        Assert.IsNull(await Shell.ChooseAsync("list", ["a", "b"], Token));
        CollectionAssert.AreEqual(new[] { "told", "closed", "asked", "asked", "list", "list", "list" }, studio.Prompts);

        studio.Answers["IFileDialogService.SelectFileAsync"] = _ => "/app.exe";
        studio.Answers["IFileDialogService.SelectDirectoryAsync"] = _ => "/folder";
        Assert.AreEqual("/app.exe", await Shell.PickProgramAsync(Token));
        Assert.AreEqual("/folder", await Shell.PickFolderAsync(Token));
    }

    [TestMethod]
    public async Task AFileOpensAtTheLineAndColumn()
    {
        await Shell.OpenAsync(Feature, 3, 5, Token);
        await Shell.ShowEvidenceAsync(Token);

        object?[] call = studio.Calls.Single(item => item.Name == "IDocumentService.OpenDocumentAsync").Arguments;
        Assert.AreEqual(Feature, ((Uri)call[0]!).LocalPath);
        OpenDocumentOptions options = (OpenDocumentOptions)call[1]!;
        Assert.AreEqual(new Microsoft.VisualStudio.RpcContracts.Utilities.Range(2, 4, 2, 4), options.Selection);
        Assert.AreEqual((true, false), (options.Activate, options.IsPreview));
        Assert.AreEqual("EvidenceWindow", studio.Windows.Single());
        Assert.IsTrue(studio.HasFocus);
    }

    [TestMethod]
    public async Task AProjectEntersTheOpenSolution()
    {
        studio.Answers["IQueryExecutionService.ExecuteRemoteExecutableAsync"] = _ => studio.Solution;
        Assert.AreEqual(ProjectAddition.Added, await Shell.AddProjectAsync(Project, Token));
        StringAssert.Contains((string)studio.Calls.Single(call => call.Name == "IQueryExecutionService.ExecuteRemoteExecutableAsync").Arguments[0]!, "App.Tests.csproj");

        studio.Answers["IQueryExecutionService.ExecuteRemoteExecutableAsync"] = _ => throw new InvalidOperationException();
        Assert.AreEqual(ProjectAddition.Failed, await Shell.AddProjectAsync(Project, Token));
        studio.Answers["IQueryExecutionService.ExecuteRemoteExecutableAsync"] = _ => throw new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => Shell.AddProjectAsync(Project, Token));
        studio.Solution = """{"Items":[]}""";
        Assert.AreEqual(ProjectAddition.NoSolution, await Shell.AddProjectAsync(Project, Token));
    }

    [TestMethod]
    public async Task OnlyProjectsWithTalosStepAreListed()
    {
        studio.Projects = """
            {"Items":[
            {"Path":"/b.csproj","ProjectReferences":[],"ActiveConfigurations":[{"PackageReferences":[{"Name":"TalosStep.Core"}]}]},
            {"Path":"/a.csproj","ProjectReferences":[{"ReferencedProjectPath":"/src/TalosStep.csproj"}],"ActiveConfigurations":[]},
            {"Path":"/A.csproj","ProjectReferences":[{"ReferencedProjectPath":"/src/TalosStep.csproj"}],"ActiveConfigurations":[]},
            {"Path":"/other.csproj","ProjectReferences":[],"ActiveConfigurations":[{"PackageReferences":[{"Name":"MSTest"}]}]}]}
            """;

        CollectionAssert.AreEqual(new[] { "/a.csproj", "/b.csproj" }, (await Shell.ListTestProjectsAsync(Token)).ToArray());
    }

    [TestMethod]
    public async Task AFailureOffersTheRestart()
    {
        int restarts = 0;
        studio.Get<EditorServer>().RestartRequested += () => restarts++;
        await Shell.ReportAsync(new InvalidOperationException(), Token);
        Assert.AreEqual(0, restarts);

        List<bool> connections = [];
        studio.Host.Connect = isRestart =>
        {
            connections.Add(isRestart);
            return new InitializeResult { ProtocolVersion = "1", HostVersion = "2.0", RuntimeVersion = "10.0" };
        };
        studio.Choices.Enqueue(Strings.RestartAction);
        await Shell.ReportAsync(new InvalidOperationException(), Token);

        Assert.AreEqual(1, restarts);
        Assert.IsTrue(connections.Single());
        Assert.HasCount(3, studio.Prompts);
        StringAssert.Contains(studio.Prompts[2], "2.0 (.NET 10.0)");

        studio.Choices.Enqueue(Strings.CloseAction);
        await studio.Create<AboutCommand>().ExecuteCommandAsync(studio.Context(), Token);
        Assert.HasCount(4, studio.Prompts);
    }

    [TestMethod]
    public async Task AboutRepeatsWhileTheUserRestarts()
    {
        List<bool> connections = [];
        studio.Host.Connect = isRestart =>
        {
            connections.Add(isRestart);
            return connections.Count == 1 ? throw new HostUnavailableException(HostFailure.RuntimeMissing, "missing") : throw new InvalidOperationException();
        };
        studio.Choices.Enqueue(Strings.RestartAction);

        await studio.Create<AboutCommand>().ExecuteCommandAsync(studio.Context(), Token);
        await studio.Create<RestartCommand>().ExecuteCommandAsync(studio.Context(), Token);

        CollectionAssert.AreEqual(new[] { false, true, true }, connections);
        StringAssert.Contains(studio.Prompts[0], Strings.RuntimeMissing);
        Assert.AreEqual(Strings.UnexpectedError, studio.Prompts[1]);
        foreach ((_, object?[] arguments) in studio.Calls.Where(call => call.Name == "IUserPromptService.ShowUserPromptWithConfigurationAsync"))
        {
            UserPromptConfiguration.OptionPrompt prompt = (UserPromptConfiguration.OptionPrompt)arguments[1]!;
            CollectionAssert.AreEqual(new[] { Strings.RestartAction, Strings.CloseAction }, prompt.Options.Select(option => option.Text).ToArray());
        }

        studio.Host.Connect = _ => throw new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => studio.Create<AboutCommand>().ExecuteCommandAsync(studio.Context(), Token));
    }

    /// <summary>Both processes of the extension find the services with these names and versions.</summary>
    [TestMethod]
    public void TheServicesHaveAFixedIdentity() => CollectionAssert.AreEqual(
        new[] { "TalosStep.RunBridge (1.0)", "TalosStep.VisualStudioInfoService (1.0)", "TalosStep.PictureBridge (1.0)" },
        new[] { IRunBridge.Configuration.ServiceDescriptor, IVisualStudioInfoService.Configuration.ServiceDescriptor, IPictureBridge.Configuration.ServiceDescriptor }
            .Select(service => service.Moniker.ToString()).ToArray());

    [TestMethod]
    public async Task EditsReachTheEditorOnlyWhenTheTextIsTheSame()
    {
        studio.Open(Feature, "one\ntwo\nthree");
        FileEditInfo edit = new() { Path = Feature, OriginalText = "one\ntwo\nthree", Edits = [new TextEditInfo(2, 2, 3, 3, "X")] };

        Assert.IsTrue(await Shell.ApplyAsync([edit], Token));
        object?[] change = studio.Calls.Single(call => call.Name == "ITextDocumentEditor.Replace").Arguments;
        Assert.AreEqual("wo\nth", ((TextRange)change[0]!).CopyToString());
        Assert.AreEqual("X", change[1]);
        Assert.IsEmpty(studio.Prompts);

        studio.CanEdit = false;
        Assert.IsFalse(await Shell.ApplyAsync([edit], Token));
        Assert.IsFalse(await Shell.ApplyAsync([new FileEditInfo { Path = Feature, OriginalText = "old", Edits = [] }], Token));
        CollectionAssert.AreEqual(new[] { Strings.NotEdited, Strings.FileChanged }, studio.Prompts);
    }

    [TestMethod]
    public async Task OnlyEvidenceOpensOutsideVisualStudio()
    {
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => Shell.OpenExternalAsync(FakeStudio.PathOf("program.exe"), Token));

        Assert.IsTrue(ShellActions.OpenerOf("x").UseShellExecute);
        await Shell.OpenExternalAsync(FakeStudio.PathOf("missing/Recording.mp4"), Token);

        // Each system reports the missing file in its own way: an exception on Windows, a message of the opener on the others.
        Assert.IsLessThanOrEqualTo(1, studio.Prompts.Length);
    }

    [TestMethod]
    public async Task PicturesAndTextsGoThroughVisualStudio()
    {
        studio.Answers["IPictureBridge.CopyTextAsync"] = _ => true;
        await Shell.CopyAsync("text", Token);
        await Shell.ShowPictureAsync("title", "description", [1], Token);
        Assert.IsEmpty(studio.Prompts);
        Assert.AreEqual(1, studio.Count("IPictureBridge.ShowAsync"));

        studio.Answers["IPictureBridge.CopyTextAsync"] = _ => false;
        await Shell.CopyAsync("text", Token);
        studio.Missing.Add(typeof(IPictureBridge));
        await Shell.CopyAsync("text", Token);
        await Shell.ShowPictureAsync("title", "description", [1], Token);
        CollectionAssert.AreEqual(new[] { Strings.CopyFailed, Strings.CopyFailed, Strings.PictureUnavailable }, studio.Prompts);
    }

    [TestMethod]
    public async Task TheSolutionIsReadAndWatched()
    {
        SolutionInfo solution = await studio.Get<ISolutionReader>().ReadAsync(Token);
        Assert.AreEqual(Path.GetDirectoryName(Project), solution.TalosStepFolder);
        CollectionAssert.AreEqual(new[] { FakeStudio.PathOf("App.csproj"), "TalosStep" }, solution.References.ToArray());

        studio.Solution = """{"Items":[]}""";
        Assert.AreSame(SolutionInfo.None, await studio.Get<ISolutionReader>().ReadAsync(Token));
    }

    [TestMethod]
    public async Task SettingsOfARunAreReadAndWritten()
    {
        RunSupport support = (RunSupport)studio.Get<IRunSupport>();
        Assert.IsTrue(await support.IsWantedAsync(RunNotice.Desktop, Token));
        Assert.IsFalse(await support.KeepsVideosAsync(Token));
        studio.Settings["talosStep.warnBeforeRun"] = (SettingValueType.Boolean, "false");
        studio.Settings["talosStep.keepPassingVideo"] = (SettingValueType.Boolean, "true");
        Assert.IsFalse(await support.IsWantedAsync(RunNotice.Desktop, Token));
        Assert.IsTrue(await support.KeepsVideosAsync(Token));

        await support.TurnOffAsync(RunNotice.Breakpoints, Token);
        await support.KeepVideosAsync(Token);
        SettingsCommit[] commits = [.. studio.Calls.Where(call => call.Name == "IUnifiedSettingsService.RequestCommitAsync").Select(call => (SettingsCommit)call.Arguments[1]!)];
        Assert.AreEqual("talosStep.explainBreakpoints=false", string.Join("=", commits[0].Values.Single().Key, commits[0].Values.Single().Value));
        Assert.AreEqual("talosStep.keepPassingVideo=true", string.Join("=", commits[1].Values.Single().Key, commits[1].Values.Single().Value));

        DebugTarget target = new(5, DateTime.UtcNow, "app");
        Assert.IsFalse(await support.AttachAsync(target, Token));
        studio.Answers["IRunBridge.AttachAsync"] = arguments => (int)arguments[0]! == 5;
        Assert.IsTrue(await support.AttachAsync(target, Token));
        studio.Missing.Add(typeof(IRunBridge));
        Assert.IsFalse(await support.AttachAsync(target, Token));
        await support.PrepareAsync(Token);
        Assert.AreEqual(1, studio.Count("IDocumentService.SaveAllAsync"));
        Assert.AreEqual("RunWindow", studio.Windows.Single());
        Assert.IsFalse(studio.HasFocus);
    }

    [TestMethod]
    public async Task TheLogKeepsItsMessagesUntilTheChannelOpens()
    {
        System.IO.Pipelines.PipeReader? reader = null;
        studio.Answers["IOutputChannelStore.CreateChannelAsync"] = arguments =>
        {
            reader = (System.IO.Pipelines.PipeReader)arguments[2]!;
            return null;
        };
        OutputLog log = studio.Get<OutputLog>();
        log.Write("first");
        log.WriteLine("line");

        await log.OpenAsync(studio.Extensibility, Token);
        await log.OpenAsync(studio.Extensibility, Token);

        Assert.AreEqual(1, studio.Count("IOutputChannelStore.CreateChannelAsync"));
        using StreamReader lines = new(reader!.AsStream());
        StringAssert.Matches(await lines.ReadLineAsync(Token), new Regex(@"^\d\d:\d\d:\d\d first$"));
        Assert.AreEqual("line", await lines.ReadLineAsync(Token));
        await reader.CompleteAsync(new IOException());
        await UntilAsync(() =>
        {
            log.WriteLine("lost");
            return typeof(OutputLog).GetField("messages", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(log)
                is System.Threading.Channels.Channel<string> { Reader.Completion.IsCompleted: true };
        });
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (!condition())
        {
            await Task.Delay(10, limit.Token);
        }
    }
}
