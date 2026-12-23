using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Configuration;
using TalosStep.VisualStudio.Creation;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Tests;

/// <summary>The settings editor and the new project dialog, without Visual Studio.</summary>
[TestClass]
public sealed class ScreenTests
{
    private readonly CultureInfo language = CultureInfo.CurrentUICulture;
    private readonly FakeShell shell = new();
    private readonly AnsweringHost host = new();
    private int closed;

    public TestContext TestContext { get; set; } = null!;

    private HostService Service => new(host, new FakeSolutions(new SolutionInfo(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "App.sln"), [])));

    [TestInitialize]
    public void UseEnglish() => CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

    [TestCleanup]
    public void Restore() => CultureInfo.CurrentUICulture = language;

    [TestMethod]
    public async Task TheEditorExplainsEachValue()
    {
        host.Answers.Enqueue(Settings(
            Info("pollMs", SettingValueKind.Milliseconds, "150", "900", SettingOrigin.File, SettingProblem.OutOfRange, max: 200, file: "900"),
            Info("evidenceRequired", SettingValueKind.Flag, "true", "false", SettingOrigin.Variable),
            Info("video", SettingValueKind.Choice, "Off", "Always", SettingOrigin.Code, place: new SourcePosition("/p/Suite.cs", 7, 9)),
            Info("stepTimeoutMs", SettingValueKind.Milliseconds, "10000", null, SettingOrigin.SetInCode, place: new SourcePosition("/p/Suite.cs", 8, 9)),
            Info("mainWindow", SettingValueKind.Text, null, null, SettingOrigin.Default, SettingProblem.Missing),
            Info("application", SettingValueKind.Executable, null, "a.exe", SettingOrigin.File, SettingProblem.NotAnExecutable),
            Info("evidenceDirectory", SettingValueKind.Folder, "/e", "/e", SettingOrigin.Default),
            Info("queueCapacity", SettingValueKind.Count, "8", "8", SettingOrigin.Default, max: 64)));
        SettingsModel model = new(Service, shell);
        await ExecuteAsync(model.OpenAsJson);
        Assert.IsEmpty(shell.Opened);

        await model.OpenAsync("/p/talosstep.json", TestContext.CancellationToken);

        CollectionAssert.AreEqual(
            new[]
            {
                "Pause between queries|Milliseconds, from 1 to 200. Default: 150|900 ms|File|The value must be from 1 to 200.",
                "Evidence is mandatory|Default: Yes|No|Variable X|",
                "Video|Default: Off|Always|Code: Suite.cs, line 7|",
                "Time of a step|Milliseconds, from 1 to 0. Default: 10000|Set in code|Code: Suite.cs, line 8|",
                "Main window|Exact title of the window|(none)|Default|A value is necessary to open and find the window.",
                "Application|Absolute path of an existing .exe file|a.exe|File|Use the absolute path of an existing .exe file.",
                "Evidence folder|Absolute path. Default: /e|/e|Default|",
                "Frames waiting|From 1 to 64. Default: 8|8|Default|",
            },
            model.Rows.Select(row => $"{row.Label}|{row.Help}|{row.InUse}|{row.Origin}|{row.Problem}").ToArray());
        CollectionAssert.AreEqual(new[] { "(not in the file)", "Yes", "No" }, model.Rows[1].Choices.Select(choice => choice.Text).ToArray());
        CollectionAssert.AreEqual(new[] { "", "Off", "Always" }, model.Rows[2].Choices.Select(choice => choice.Value).ToArray());
        Assert.IsEmpty(model.Rows[0].Choices);
        Assert.AreEqual("Default: true", SettingText.Help(Info("evidenceRequired", (SettingValueKind)99, "true", null, SettingOrigin.Default)));

        await ExecuteAsync(model.Rows[2].ShowPlace);
        await ExecuteAsync(model.Rows[0].ShowPlace);
        Assert.AreEqual((true, false), (model.Rows[2].HasPlace, model.Rows[0].HasPlace));
        await ExecuteAsync(model.OpenAsJson);
        CollectionAssert.AreEqual(new[] { "/p/Suite.cs:7:9", "/p/talosstep.json:1:1" }, shell.Opened);
    }

    [TestMethod]
    public async Task ProblemsOfTheFileAreShownTogether()
    {
        host.Answers.Enqueue(new SettingsResult { Settings = [], UnknownKeys = ["a", "b"], Mistake = new JsonProblem(2, 5), IsCodePartial = true });
        host.Answers.Enqueue(new SettingsResult { Settings = [], UnknownKeys = [], Mistake = new JsonProblem(1, 1), HasComments = true });
        SettingsModel model = new(Service, shell);

        await model.OpenAsync("/p/talosstep.json", TestContext.CancellationToken);
        string[] first = model.Message.Split(Environment.NewLine);
        await ExecuteAsync(model.Reload);

        Assert.HasCount(3, first);
        StringAssert.Contains(first[0], "line 2, column 5");
        StringAssert.Contains(first[1], "a, b");
        Assert.AreEqual(Strings.SettingsComments, model.Message);
        host.Answers.Enqueue(new SettingsResult { Settings = [], UnknownKeys = ["a"] });
        await ExecuteAsync(model.Reload);
        StringAssert.EndsWith(model.Message, ": a.");
    }

    [TestMethod]
    public async Task SavingSendsOnlyWhatChanged()
    {
        SettingsModel model = await OpenedAsync();
        model.Rows[0].Text = "50";
        model.Rows[1].Text = string.Empty;
        host.Answers.Enqueue(new SaveSettingsResult(SaveStatus.Saved));
        host.Answers.Enqueue(Settings());

        await ExecuteAsync(model.Save);

        SaveSettingsRequest request = host.Requests.OfType<SaveSettingsRequest>().Single();
        CollectionAssert.AreEqual(new[] { new SettingChange("pollMs", "50"), new SettingChange("queueCapacity", null) }, request.Changes.ToArray());
        Assert.AreEqual("text", request.KnownText);
        Assert.AreEqual("Saved.", model.Status);

        await ExecuteAsync(model.Save);
        Assert.AreEqual("Nothing changed.", model.Status);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AFileChangedOutsideNeedsAnAnswer(bool answer)
    {
        SettingsModel model = await OpenedAsync();
        model.Rows[0].Text = "50";
        shell.Answer = answer;
        host.Answers.Enqueue(new SaveSettingsResult(SaveStatus.ChangedOutside));
        host.Answers.Enqueue(new SaveSettingsResult(SaveStatus.Unavailable));

        await ExecuteAsync(model.Save);

        CollectionAssert.AreEqual(
            answer ? new[] { false, true } : new[] { false },
            host.Requests.OfType<SaveSettingsRequest>().Select(request => request.AcceptOtherChanges).ToArray());
        Assert.AreEqual(answer ? "The file could not be read or written. Nothing was saved." : string.Empty, model.Status);
        Assert.AreEqual("50", model.Rows[0].Text);
    }

    [TestMethod]
    [DataRow(SaveStatus.InvalidValue, "Pause between queries: the value is not valid. Nothing was saved.")]
    [DataRow(SaveStatus.Malformed, "The JSON has a mistake, so nothing was saved. Correct it with Open as JSON.")]
    public async Task ARefusedSaveSaysWhy(SaveStatus status, string expected)
    {
        SettingsModel model = await OpenedAsync();
        model.Rows[0].Text = "x";
        host.Answers.Enqueue(new SaveSettingsResult(status, "pollMs"));

        await ExecuteAsync(model.Save);

        Assert.AreEqual(expected, model.Status);
    }

    [TestMethod]
    public async Task BrowseFillsTheValueAndKeepsItWhenTheUserGivesUp()
    {
        host.Answers.Enqueue(Settings(
            Info("application", SettingValueKind.Executable, null, "a", SettingOrigin.File, file: "a"),
            Info("evidenceDirectory", SettingValueKind.Folder, "/e", "/e", SettingOrigin.Default)));
        SettingsModel model = new(Service, shell);
        await model.OpenAsync("/p/talosstep.json", TestContext.CancellationToken);
        shell.Folder = "/new";

        await ExecuteAsync(model.Rows[0].Browse);
        await ExecuteAsync(model.Rows[1].Browse);

        Assert.AreEqual(("a", "/new"), (model.Rows[0].Text, model.Rows[1].Text));
    }

    [TestMethod]
    public async Task AFailureIsReportedAndASecondClickIsIgnored()
    {
        SettingsModel model = new(Service, shell);
        await ExecuteAsync(model.OpenAsJson);
        await model.OpenAsync("/p/talosstep.json", TestContext.CancellationToken);
        Assert.IsInstanceOfType<InvalidOperationException>(shell.Reported.Single());

        ExclusiveCommand commands = new(shell);
        TaskCompletionSource first = new();
        int runs = 0;
        Task running = commands.RunAsync(_ => { runs++; return first.Task; }, TestContext.CancellationToken);
        await commands.RunAsync(_ => { runs++; return Task.CompletedTask; }, TestContext.CancellationToken);
        first.SetResult();
        await running;
        Assert.AreEqual(1, runs);
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => commands.RunAsync(_ => throw new OperationCanceledException(), TestContext.CancellationToken));
        Assert.HasCount(1, shell.Reported);
    }

    [TestMethod]
    public void SettingsFilesAreFoundNextToTheProjects()
    {
        string root = System.IO.Path.GetTempPath();
        string[] projects = [System.IO.Path.Combine(root, "b", "B.csproj"), System.IO.Path.Combine(root, "a", "A.csproj"), System.IO.Path.Combine(root, "a", "A2.csproj")];

        CollectionAssert.AreEqual(
            new[] { System.IO.Path.Combine(root, "a", "talosstep.json") },
            SettingsFinder.Find(projects, path => path.Contains(System.IO.Path.DirectorySeparatorChar + "a" + System.IO.Path.DirectorySeparatorChar)).ToArray());
    }

    [TestMethod]
    public async Task TheDialogCreatesTheProjectAndOpensTheFeature()
    {
        NewProjectModel model = await PreparedAsync();
        Assert.AreEqual((true, false, true, false), (model.ScreenshotOnFailure, model.VideoOnFailure, model.SampleFeature, model.Lifecycle));
        List<bool> edits = [];
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(model.CanEdit))
            {
                edits.Add(model.CanEdit);
            }
        };
        model.Name = " Folha.Testes ";
        shell.Program = "/app.exe";
        await ExecuteAsync(model.BrowseApplication);
        model.SelectedWindow = "Folha";
        model.SelectedWindow = null;
        (model.ScreenshotOnFailure, model.VideoOnFailure, model.SampleFeature, model.Lifecycle) = (false, true, false, true);
        host.Answers.Enqueue(new NewProjectResult { Problems = [], ProjectFile = "/p/P.csproj", FeatureFile = "/p/a.feature" });

        await ExecuteAsync(model.Create);

        NewProjectRequest request = host.Requests.OfType<NewProjectRequest>().Single();
        Assert.AreEqual(("Folha.Testes", "/app.exe", "Folha"), (request.Name, request.Application, request.WindowTitle));
        Assert.AreEqual((false, true, false, true), (request.ScreenshotOnFailure, request.VideoOnFailure, request.SampleFeature, request.Lifecycle));
        Assert.AreEqual(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetTempPath()), request.Folder);
        CollectionAssert.AreEqual(new[] { "/p/P.csproj" }, shell.Added);
        CollectionAssert.AreEqual(new[] { "/p/a.feature:1:1" }, shell.Opened);
        Assert.AreEqual((1, true, string.Empty), (closed, model.CanEdit, model.Message));
        CollectionAssert.AreEqual(new[] { false, true }, edits);
    }

    [TestMethod]
    public async Task ARefusedProjectShowsTheReasonsAndTheOutput()
    {
        NewProjectModel model = await PreparedAsync();
        shell.Folder = "/other";
        await ExecuteAsync(model.BrowseFolder);
        await ExecuteAsync(model.BrowseApplication);
        host.Answers.Enqueue(new NewProjectResult { Problems = [NewProjectProblem.Name, NewProjectProblem.Template], Output = "details" });

        await ExecuteAsync(model.Create);

        Assert.AreEqual("/other", model.Folder);
        Assert.HasCount(2, model.Message.Split(Environment.NewLine));
        Assert.AreEqual((0, "details", true), (closed, model.Output, model.CanEdit));
    }

    [TestMethod]
    public async Task AProjectThatDoesNotEnterTheSolutionIsRemoved()
    {
        NewProjectModel model = await PreparedAsync();
        shell.Addition = ProjectAddition.Failed;
        host.Answers.Enqueue(new NewProjectResult { Problems = [], ProjectFile = "/p/P.csproj" });
        host.Answers.Enqueue(true);

        await ExecuteAsync(model.Create);

        Assert.AreEqual("/p/P.csproj", host.Requests.OfType<ProjectRequest>().Single().ProjectFile);
        StringAssert.Contains(model.Message, "were removed");
        Assert.AreEqual(0, closed);
    }

    [TestMethod]
    public async Task WithoutASolutionTheUserLearnsWhereTheProjectIs()
    {
        NewProjectModel model = await PreparedAsync();
        shell.Addition = ProjectAddition.NoSolution;
        host.Answers.Enqueue(new NewProjectResult { Problems = [], ProjectFile = "/p/P.csproj" });

        await ExecuteAsync(model.Create);

        StringAssert.Contains(shell.Told.Single(), "/p/P.csproj");
        Assert.AreEqual((1, 0), (closed, shell.Opened.Count));
    }

    [TestMethod]
    public async Task WithoutASolutionTheHelperUsesTheFolderOfTheUser()
    {
        HostService service = new(host, new FakeSolutions(SolutionInfo.None));

        Assert.AreEqual(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), await service.FindFolderAsync(TestContext.CancellationToken));
    }

    private static SettingsResult Settings(params SettingInfo[] settings) => new() { Text = "text", Settings = settings, UnknownKeys = [] };

    private static SettingInfo Info(
        string name,
        SettingValueKind kind,
        string? standard,
        string? value,
        SettingOrigin origin,
        SettingProblem problem = SettingProblem.None,
        int max = 0,
        string? file = null,
        SourcePosition? place = null) => new()
        {
            Name = name,
            Kind = kind,
            Variable = "X",
            Default = standard,
            Minimum = 1,
            Maximum = max,
            Choices = kind == SettingValueKind.Choice ? ["Off", "Always"] : [],
            FileValue = file,
            Value = value,
            Origin = origin,
            Problem = problem,
            Places = place is null ? [] : [place],
        };

    private async Task ExecuteAsync(IAsyncCommand command) => await command.ExecuteAsync(null, null!, TestContext.CancellationToken);

    private async Task<SettingsModel> OpenedAsync()
    {
        host.Answers.Enqueue(Settings(
            Info("pollMs", SettingValueKind.Milliseconds, "150", "9", SettingOrigin.File, max: 200, file: "9"),
            Info("queueCapacity", SettingValueKind.Count, "8", "9", SettingOrigin.File, max: 64, file: "9")));
        SettingsModel model = new(Service, shell);
        await model.OpenAsync("/p/talosstep.json", TestContext.CancellationToken);
        return model;
    }

    private async Task<NewProjectModel> PreparedAsync()
    {
        host.Answers.Enqueue(new WindowListResult { Titles = ["Folha"] });
        NewProjectModel model = new(Service, shell, () => closed++);
        await model.PrepareAsync(TestContext.CancellationToken);
        CollectionAssert.AreEqual(new[] { "Folha" }, model.Windows.ToArray());
        host.Answers.Enqueue(new WindowListResult { Titles = ["A", "B"] });
        await ExecuteAsync(model.RefreshWindows);
        Assert.HasCount(2, model.Windows);
        return model;
    }
}
