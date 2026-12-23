using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Configuration;

/// <summary>One item of a closed list.</summary>
[DataContract]
internal sealed class SettingChoice(string value, string text)
{
    [DataMember]
    public string Value { get; } = value;

    [DataMember]
    public string Text { get; } = text;
}

/// <summary>One setting on the screen.</summary>
[DataContract]
internal sealed class SettingRow : NotifyPropertyChangedObject
{
    private string text;

    public SettingRow(SettingInfo setting, IShell shell, ExclusiveCommand commands)
    {
        Info = setting;
        text = Original;
        Label = SettingText.Label(setting);
        Help = SettingText.Help(setting);
        InUse = SettingText.InUse(setting);
        Origin = SettingText.Origin(setting);
        Problem = SettingText.Problem(setting);
        IsChoice = setting.Kind is SettingValueKind.Flag or SettingValueKind.Choice;
        Choices = IsChoice ? SettingText.Choices(setting) : [];
        CanBrowse = setting.Kind is SettingValueKind.Executable or SettingValueKind.Folder;
        HasPlace = setting.Places.Count > 0;
        Browse = commands.Create(async cancellationToken =>
        {
            string? path = setting.Kind == SettingValueKind.Folder
                ? await shell.PickFolderAsync(cancellationToken).ConfigureAwait(false)
                : await shell.PickProgramAsync(cancellationToken).ConfigureAwait(false);
            Text = path ?? Text;
        });
        ShowPlace = commands.Create(cancellationToken => HasPlace
            ? shell.OpenAsync(setting.Places[0].Path, setting.Places[0].Line, setting.Places[0].Column, cancellationToken)
            : Task.CompletedTask);
    }

    public SettingInfo Info { get; }

    [DataMember]
    public string Label { get; }

    [DataMember]
    public string Help { get; }

    /// <summary>The value that the user edits. Empty leaves the key out of the file.</summary>
    [DataMember]
    public string Text
    {
        get => text;
        set => SetProperty(ref text, value);
    }

    [DataMember]
    public string InUse { get; }

    [DataMember]
    public string Origin { get; }

    [DataMember]
    public string Problem { get; }

    [DataMember]
    public bool IsChoice { get; }

    [DataMember]
    public IReadOnlyList<SettingChoice> Choices { get; }

    [DataMember]
    public bool CanBrowse { get; }

    [DataMember]
    public bool HasPlace { get; }

    [DataMember]
    public AsyncCommand Browse { get; }

    [DataMember]
    public AsyncCommand ShowPlace { get; }

    /// <summary>The change to write, or null when the user did not touch the value.</summary>
    public SettingChange? Change => Text == Original ? null : new SettingChange(Info.Name, Text.Length == 0 ? null : Text);

    private string Original => Info.FileValue ?? string.Empty;
}

/// <summary>The settings editor.</summary>
[DataContract]
internal sealed class SettingsModel : NotifyPropertyChangedObject
{
    private readonly HostService host;
    private readonly IShell shell;
    private readonly ExclusiveCommand commands;
    private string path = string.Empty;
    private string message = string.Empty;
    private string status = string.Empty;
    private string? knownText;

    public SettingsModel(HostService host, IShell shell)
    {
        this.host = host;
        this.shell = shell;
        commands = new ExclusiveCommand(shell);
        Save = commands.Create(SaveAsync);
        Reload = commands.Create(ReadAsync);
        OpenAsJson = commands.Create(cancellationToken => Path.Length > 0 ? shell.OpenAsync(Path, 1, 1, cancellationToken) : Task.CompletedTask);
    }

    [DataMember]
    public string Path
    {
        get => path;
        private set => SetProperty(ref path, value);
    }

    /// <summary>What is wrong with the file.</summary>
    [DataMember]
    public string Message
    {
        get => message;
        private set => SetProperty(ref message, value);
    }

    /// <summary>The result of the last action.</summary>
    [DataMember]
    public string Status
    {
        get => status;
        private set => SetProperty(ref status, value);
    }

    [DataMember]
    public ObservableList<SettingRow> Rows { get; } = [];

    [DataMember]
    public AsyncCommand Save { get; }

    [DataMember]
    public AsyncCommand Reload { get; }

    [DataMember]
    public AsyncCommand OpenAsJson { get; }

    [DataMember]
    public string SaveText { get; } = Strings.SaveAction;

    [DataMember]
    public string ReloadText { get; } = Strings.SettingsReload;

    [DataMember]
    public string OpenAsJsonText { get; } = Strings.OpenAsJson;

    [DataMember]
    public string BrowseText { get; } = Strings.BrowseAction;

    [DataMember]
    public string ShowPlaceText { get; } = Strings.ShowPlace;

    [DataMember]
    public string FileText { get; } = Strings.ColumnFile;

    [DataMember]
    public string InUseText { get; } = Strings.ColumnInUse;

    [DataMember]
    public string OriginText { get; } = Strings.ColumnOrigin;

    [DataMember]
    public string Note { get; } = Strings.SettingsVariablesNote;

    public Task OpenAsync(string file, CancellationToken cancellationToken)
    {
        Path = file;
        return commands.RunAsync(ReadAsync, cancellationToken);
    }

    private async Task ReadAsync(CancellationToken cancellationToken)
    {
        Status = string.Empty;
        await ShowAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ShowAsync(CancellationToken cancellationToken)
    {
        SettingsResult result = await host.InvokeAsync<SettingsResult>(
            ProtocolInfo.ReadSettingsMethod, new ReadSettingsRequest { Path = Path }, cancellationToken).ConfigureAwait(false);
        knownText = result.Text;
        Message = SettingText.Message(result);
        Rows.Clear();
        Rows.AddRange(result.Settings.Select(setting => new SettingRow(setting, shell, commands)));
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        SettingChange[] changes = [.. Rows.Select(row => row.Change).OfType<SettingChange>()];
        if (changes.Length == 0)
        {
            Status = Strings.SettingsNothing;
            return;
        }

        SaveSettingsResult result = await SendAsync(changes, acceptOtherChanges: false, cancellationToken).ConfigureAwait(false);
        if (result.Status == SaveStatus.ChangedOutside)
        {
            if (!await shell.AskAsync(Strings.SettingsChangedOutside, Strings.SettingsApply, Strings.CancelAction, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            result = await SendAsync(changes, acceptOtherChanges: true, cancellationToken).ConfigureAwait(false);
        }

        if (result.Status == SaveStatus.Saved)
        {
            await ShowAsync(cancellationToken).ConfigureAwait(false);
        }

        Status = result.Status switch
        {
            SaveStatus.Saved => Strings.SettingsSaved,
            SaveStatus.InvalidValue => SettingText.Format(nameof(Strings.SettingsInvalid), Strings.Get("Setting_" + result.Setting)),
            SaveStatus.Malformed => Strings.SettingsMalformed,
            _ => Strings.SettingsUnavailable,
        };
    }

    private Task<SaveSettingsResult> SendAsync(SettingChange[] changes, bool acceptOtherChanges, CancellationToken cancellationToken) =>
        host.InvokeAsync<SaveSettingsResult>(
            ProtocolInfo.SaveSettingsMethod,
            new SaveSettingsRequest { Path = Path, KnownText = knownText, Changes = changes, AcceptOtherChanges = acceptOtherChanges },
            cancellationToken);
}
