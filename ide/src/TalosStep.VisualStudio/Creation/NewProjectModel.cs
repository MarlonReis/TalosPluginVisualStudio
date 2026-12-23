using System;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Configuration;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Creation;

/// <summary>The dialog that creates a test project.</summary>
[DataContract]
internal sealed class NewProjectModel : NotifyPropertyChangedObject
{
    private readonly HostService host;
    private readonly IShell shell;
    private readonly Action close;
    private string name = "UITests";
    private string folder = string.Empty;
    private string application = string.Empty;
    private string windowTitle = string.Empty;
    private string? selectedWindow;
    private string message = string.Empty;
    private string output = string.Empty;
    private bool canEdit = true;

    /// <param name="host">Creates the files.</param>
    /// <param name="shell">Shows the result.</param>
    /// <param name="close">Closes the dialog.</param>
    public NewProjectModel(HostService host, IShell shell, Action close)
    {
        this.host = host;
        this.shell = shell;
        this.close = close;
        ExclusiveCommand commands = new(shell);
        BrowseFolder = commands.Create(async cancellationToken => Folder = await shell.PickFolderAsync(cancellationToken).ConfigureAwait(false) ?? Folder);
        BrowseApplication = commands.Create(
            async cancellationToken => Application = await shell.PickProgramAsync(cancellationToken).ConfigureAwait(false) ?? Application);
        RefreshWindows = commands.Create(ListWindowsAsync);
        Create = commands.Create(CreateAsync);
    }

    [DataMember]
    public string Name
    {
        get => name;
        set => SetProperty(ref name, value);
    }

    [DataMember]
    public string Folder
    {
        get => folder;
        set => SetProperty(ref folder, value);
    }

    [DataMember]
    public string Application
    {
        get => application;
        set => SetProperty(ref application, value);
    }

    [DataMember]
    public string WindowTitle
    {
        get => windowTitle;
        set => SetProperty(ref windowTitle, value);
    }

    /// <summary>A pick in the list fills the title.</summary>
    [DataMember]
    public string? SelectedWindow
    {
        get => selectedWindow;
        set
        {
            SetProperty(ref selectedWindow, value);
            WindowTitle = value ?? WindowTitle;
        }
    }

    [DataMember]
    public ObservableList<string> Windows { get; } = [];

    [DataMember]
    public bool ScreenshotOnFailure { get; set; } = true;

    [DataMember]
    public bool VideoOnFailure { get; set; }

    [DataMember]
    public bool SampleFeature { get; set; } = true;

    [DataMember]
    public bool Lifecycle { get; set; }

    [DataMember]
    public string Message
    {
        get => message;
        private set => SetProperty(ref message, value);
    }

    /// <summary>The output of the command, only after a failure.</summary>
    [DataMember]
    public string Output
    {
        get => output;
        private set => SetProperty(ref output, value);
    }

    /// <summary>False while the project is being created.</summary>
    [DataMember]
    public bool CanEdit
    {
        get => canEdit;
        private set => SetProperty(ref canEdit, value);
    }

    [DataMember]
    public AsyncCommand BrowseFolder { get; }

    [DataMember]
    public AsyncCommand BrowseApplication { get; }

    [DataMember]
    public AsyncCommand RefreshWindows { get; }

    [DataMember]
    public AsyncCommand Create { get; }

    [DataMember]
    public string NameText { get; } = Strings.NewProjectName;

    [DataMember]
    public string FolderText { get; } = Strings.NewProjectFolder;

    [DataMember]
    public string ApplicationText { get; } = Strings.NewProjectApplication;

    [DataMember]
    public string WindowText { get; } = Strings.NewProjectWindow;

    [DataMember]
    public string WindowsText { get; } = Strings.NewProjectWindows;

    [DataMember]
    public string RefreshText { get; } = Strings.NewProjectRefresh;

    [DataMember]
    public string BrowseText { get; } = Strings.BrowseAction;

    [DataMember]
    public string ScreenshotText { get; } = Strings.NewProjectScreenshot;

    [DataMember]
    public string VideoText { get; } = Strings.NewProjectVideo;

    [DataMember]
    public string SampleText { get; } = Strings.NewProjectSample;

    [DataMember]
    public string LifecycleText { get; } = Strings.NewProjectLifecycle;

    [DataMember]
    public string CreateText { get; } = Strings.CreateAction;

    /// <summary>Fills the folder and the list of windows before the dialog opens.</summary>
    public async Task PrepareAsync(CancellationToken cancellationToken)
    {
        Folder = await host.FindFolderAsync(cancellationToken).ConfigureAwait(false);
        await ListWindowsAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ListWindowsAsync(CancellationToken cancellationToken)
    {
        WindowListResult result = await host.InvokeAsync<WindowListResult>(
            ProtocolInfo.ListWindowsMethod, new EmptyRequest(), cancellationToken).ConfigureAwait(false);
        Windows.Clear();
        Windows.AddRange(result.Titles);
    }

    private async Task CreateAsync(CancellationToken cancellationToken)
    {
        (CanEdit, Message, Output) = (false, Strings.Creating, string.Empty);
        bool isDone = false;
        try
        {
            isDone = await TryCreateAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Message = Message == Strings.Creating ? string.Empty : Message;
            CanEdit = true;
        }

        if (isDone)
        {
            close();
        }
    }

    private async Task<bool> TryCreateAsync(CancellationToken cancellationToken)
    {
        NewProjectResult result = await host.InvokeAsync<NewProjectResult>(
            ProtocolInfo.CreateProjectMethod,
            new NewProjectRequest
            {
                Name = Name.Trim(),
                Folder = Folder.Trim(),
                Application = Application.Trim(),
                WindowTitle = WindowTitle,
                ScreenshotOnFailure = ScreenshotOnFailure,
                VideoOnFailure = VideoOnFailure,
                SampleFeature = SampleFeature,
                Lifecycle = Lifecycle,
            },
            cancellationToken).ConfigureAwait(false);
        if (result.ProjectFile is not { } project)
        {
            Message = string.Join(Environment.NewLine, result.Problems.Select(problem => Strings.Get("New_" + problem)));
            Output = result.Output;
            return false;
        }

        switch (await shell.AddProjectAsync(project, cancellationToken).ConfigureAwait(false))
        {
            case ProjectAddition.Failed:
                await host.InvokeAsync<bool>(
                    ProtocolInfo.DiscardProjectMethod, new ProjectRequest { ProjectFile = project }, cancellationToken).ConfigureAwait(false);
                Message = Strings.NewProjectNotAdded;
                return false;
            case ProjectAddition.NoSolution:
                await shell.TellAsync(SettingText.Format(nameof(Strings.NewProjectNoSolution), project), cancellationToken).ConfigureAwait(false);
                break;
        }

        if (result.FeatureFile is { } feature)
        {
            await shell.OpenAsync(feature, 1, 1, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }
}
