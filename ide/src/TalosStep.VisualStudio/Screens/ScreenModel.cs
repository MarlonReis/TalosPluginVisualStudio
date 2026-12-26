using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Cases;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Screens;

/// <summary>What the inspector and the recorder have in common: the window that they watch, and the explanation of a failure.</summary>
[DataContract]
internal abstract class ScreenModel : NotifyPropertyChangedObject
{
    private readonly ExclusiveCommand work;
    private readonly LastCaret caret;
    private string selectedWindow = string.Empty;
    private string message = Strings.ScreenChoose;
    private string maskNote = string.Empty;
    private bool canRestart;

    protected ScreenModel(InspectorService service, IShell shell, LastCaret caret)
    {
        (Service, Shell, this.caret) = (service, shell, caret);
        work = new ExclusiveCommand(shell);
        RefreshWindows = Create(ListWindowsAsync);
        Restart = Create(async token =>
        {
            await service.RestartAsync(token);
            await ListWindowsAsync(token);
        });
    }

    [DataMember]
    public ObservableList<FilterChoice> Windows { get; } = [];

    /// <summary>The ID of the window. The list sets it.</summary>
    [DataMember]
    public string SelectedWindow
    {
        get => selectedWindow;
        set
        {
            // The list sends null while its items change.
            if (value is not null && SetProperty(ref selectedWindow, value))
            {
                OnWindowChanged();
            }
        }
    }

    [DataMember]
    public string Message
    {
        get => message;
        protected set => SetProperty(ref message, value);
    }

    /// <summary>Tells when the list of hidden controls may not be complete.</summary>
    [DataMember]
    public string MaskNote
    {
        get => maskNote;
        private set => SetProperty(ref maskNote, value);
    }

    [DataMember]
    public bool CanRestart
    {
        get => canRestart;
        private set => SetProperty(ref canRestart, value);
    }

    [DataMember]
    public AsyncCommand RefreshWindows { get; }

    [DataMember]
    public AsyncCommand Restart { get; }

    [DataMember]
    public string WindowText { get; } = Strings.ScreenWindow;

    [DataMember]
    public string RefreshText { get; } = Strings.ScreenRefresh;

    [DataMember]
    public string RestartText { get; } = Strings.ScreenRestart;

    protected InspectorService Service { get; }

    protected IShell Shell { get; }

    protected IReadOnlyList<string> Masks { get; private set; } = [];

    protected IReadOnlyList<ScreenWindow> Known { get; private set; } = [];

    /// <summary>Reads the windows when the user opens this one.</summary>
    public Task OpenAsync(CancellationToken cancellationToken) => RunAsync(ListWindowsAsync, cancellationToken);

    /// <summary>
    /// Reads the windows. The application of the tests comes first, and it is chosen when it has one window. An application of the
    /// administrator is listed, but it cannot be read.
    /// </summary>
    public async Task ListWindowsAsync(CancellationToken cancellationToken)
    {
        ScreenWindowList list = await Service.InvokeAsync<ScreenWindowList>(ProtocolInfo.ScreenWindowsMethod, new EmptyRequest(), cancellationToken);
        IReadOnlyList<string> tested = await Service.ListApplicationsAsync(cancellationToken);
        bool IsTested(ScreenWindow window) => tested.Contains(window.Process, StringComparer.OrdinalIgnoreCase);
        ScreenWindow[] own = [.. list.Windows.Where(IsTested)];
        Known = [.. own, .. list.Windows.Where(window => !IsTested(window))];
        string kept = selectedWindow;
        FilterChoice[] choices = [.. Known.Select(window => new FilterChoice(window.Id, string.Concat(
            $"{window.Title} ({window.Process})",
            IsTested(window) ? " - " + Strings.ScreenTested : string.Empty,
            window.IsAccessible ? string.Empty : " - " + Strings.ScreenNoAccess)))];
        string chosen = Known.Any(window => window.Id == kept) ? kept : own is [var only] ? only.Id : string.Empty;

        // The list loses its choice when its items change, and Visual Studio does not send a value again that did not change.
        if (!Windows.SequenceEqual(choices))
        {
            selectedWindow = string.Empty;
            RaiseNotifyPropertyChangedEvent(nameof(SelectedWindow));
            Windows.Clear();
            Windows.AddRange(choices);
            selectedWindow = chosen;
            RaiseNotifyPropertyChangedEvent(nameof(SelectedWindow));
            if (chosen != kept)
            {
                OnWindowChanged();
            }
        }

        await ReadMasksAsync(cancellationToken);
        Message = list.Windows.Count == 0 ? Strings.ScreenNoWindows : SelectedWindow.Length == 0 ? Strings.ScreenChoose : string.Empty;
    }

    protected AsyncCommand Create(Func<CancellationToken, Task> action) => new((_, cancellationToken) => RunAsync(action, cancellationToken));

    protected AsyncCommand Create(Func<string, CancellationToken, Task> action) =>
        new((parameter, cancellationToken) => RunAsync(token => action(parameter as string ?? string.Empty, token), cancellationToken));

    /// <summary>One action at a time. An expected failure becomes a text in the window, with the button that solves it.</summary>
    protected Task RunAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken) => work.RunAsync(
        async token =>
        {
            try
            {
                await action(token);
                CanRestart = false;
            }
            catch (HostUnavailableException exception) when (Explain(exception) is { } text)
            {
                Message = text;
                CanRestart = exception.Failure == HostFailure.RestartLimitReached || exception.ErrorCode == ProtocolErrorCodes.ScreenStalled;
                OnFailed();
            }
        },
        cancellationToken);

    /// <summary>The chosen window, when it can be read. Otherwise it explains why not.</summary>
    protected string? Window()
    {
        if (Known.FirstOrDefault(window => window.Id == selectedWindow) is not { } found)
        {
            Message = Strings.ScreenChoose;
            return null;
        }

        Message = found.IsAccessible ? string.Empty : Strings.ScreenElevated;
        return found.IsAccessible ? found.Id : null;
    }

    /// <summary>Where new code goes: the last place of the cursor in a file of this kind.</summary>
    protected SourcePosition? Place(string extension, string explanation)
    {
        if (caret.Place is { } place && place.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            return place;
        }

        Message = explanation;
        return null;
    }

    /// <summary>Changes the files, or tells why the helper process refused.</summary>
    protected async Task<bool> ApplyAsync(EditResult result, CancellationToken cancellationToken)
    {
        if (result.Refusal != EditRefusal.None)
        {
            Message = ScreenTexts.Explain(result.Refusal);
            return false;
        }

        if (!await Shell.ApplyAsync(result.Files, cancellationToken))
        {
            return false;
        }

        Message = Strings.ScreenInserted;
        return true;
    }

    protected virtual void OnWindowChanged()
    {
    }

    protected virtual void OnFailed()
    {
    }

    internal static string? Explain(HostUnavailableException exception) => (exception.Failure, exception.ErrorCode) switch
    {
        (HostFailure.RuntimeMissing, _) => Strings.ScreenRuntimeMissing,
        (HostFailure.RestartLimitReached, _) => Strings.ScreenStopped,
        (_, ProtocolErrorCodes.WindowGone) => Strings.ScreenGone,
        (_, ProtocolErrorCodes.ScreenStalled) => Strings.ScreenStalled,
        (_, ProtocolErrorCodes.NoRecording) => Strings.RecorderLost,
        (_, ProtocolErrorCodes.SecretValue) => Strings.RecorderSecret,
        _ => null,
    };

    private async Task ReadMasksAsync(CancellationToken cancellationToken)
    {
        MaskList masks = await Service.ListMasksAsync(cancellationToken);
        Masks = masks.Ids;
        MaskNote = masks.IsCertain ? string.Empty : Strings.ScreenMasksUnknown;
    }
}
