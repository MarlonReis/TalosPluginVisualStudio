using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;
using TalosStep.VisualStudio.Screens;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Evidence;

/// <summary>The evidence window: the steps, the picture of a moment, the failure and the last run that passed.</summary>
[DataContract]
internal sealed class EvidenceModel : NotifyPropertyChangedObject, IDisposable
{
    private readonly object gate = new();
    private readonly EvidenceService service;
    private readonly IShell shell;
    private readonly RunCenter runs;
    private readonly IRunSupport support;
    private CancellationTokenSource showing = new();
    private EvidenceRequest? request;
    private EvidenceAttempt? attempt;
    private EvidenceComparison comparison = new() { PassedStatus = EvidenceStatus.Missing };
    private EvidenceRow? row;
    private ShownPicture? current;
    private ShownPicture? passed;
    private string title = string.Empty;
    private string message = Strings.EvidenceNothing;
    private string details = string.Empty;
    private string facts = string.Empty;
    private string passedFacts = string.Empty;
    private string notice = string.Empty;
    private string passedNotice = string.Empty;
    private string differenceNotice = string.Empty;
    private string selected = string.Empty;
    private string? image;
    private string? passedImage;
    private double position;
    private double length;
    private bool hasAttempt;
    private bool hasVideo;
    private bool hasPassed;
    private bool canKeep;
    private bool canRestart;
    private bool isMarking;
    private bool isCleaning;
    private string cleanProject = string.Empty;
    private string cleanTotal = string.Empty;

    public EvidenceModel(EvidenceService service, IShell shell, RunCenter runs, IRunSupport support)
    {
        (this.service, this.shell, this.runs, this.support) = (service, shell, runs, support);
        ExclusiveCommand work = new(shell);
        Select = new AsyncCommand((key, _) =>
        {
            Selected = key as string ?? string.Empty;
            return Task.CompletedTask;
        });
        OpenFolder = work.Create(ChooseFolderAsync);
        GoToStep = work.Create(token => GoAsync(step => step.Position, token));
        GoToDefinition = work.Create(token => GoAsync(step => step.Definition, token));
        RunAgain = work.Create(RunAgainAsync);
        CopySummary = work.Create(token => attempt is { } shown ? shell.CopyAsync(EvidenceTexts.Summary(shown, Current(row)), token) : Task.CompletedTask);
        ShowFolder = work.Create(token => attempt is { } shown ? shell.OpenExternalAsync(shown.Folder, token) : Task.CompletedTask);
        OpenPlayer = work.Create(token => attempt?.VideoPath is { } video ? shell.OpenExternalAsync(video, token) : Task.CompletedTask);
        Enlarge = work.Create(EnlargeAsync);
        KeepVideos = work.Create(KeepVideosAsync);
        Restart = work.Create(RestartAsync);
        ListClean = work.Create(ListCleanAsync);
        ChooseAll = work.Create(_ => ChooseAllAsync());
        DeleteChosen = work.Create(DeleteChosenAsync);
        CloseClean = work.Create(_ => CloseCleanAsync());
    }

    [DataMember]
    public ObservableList<EvidenceRow> Rows { get; } = [];

    [DataMember]
    public ObservableList<PictureRow> Pictures { get; } = [];

    [DataMember]
    public ObservableList<CleanRow> CleanRows { get; } = [];

    /// <summary>The key of the step. The list and the timeline set it.</summary>
    [DataMember]
    public string Selected
    {
        get => selected;
        set
        {
            // The list sends null while its items change.
            if (value is not null && SetProperty(ref selected, value))
            {
                _ = ShowAsync(movesTimeline: true);
            }
        }
    }

    /// <summary>The position of the timeline in milliseconds.</summary>
    [DataMember]
    public double Position
    {
        get => position;
        set
        {
            if (attempt is { } shown && SetProperty(ref position, value) && hasVideo)
            {
                string key = $"{EvidenceTimeline.StepAt(shown.Steps, value)}";
                if (SetProperty(ref selected, key, nameof(Selected)))
                {
                    row = Rows.FirstOrDefault(item => item.Key == key);
                }

                _ = ShowAsync(movesTimeline: false);
            }
        }
    }

    [DataMember]
    public double Length
    {
        get => length;
        private set => SetProperty(ref length, value);
    }

    [DataMember]
    public string Title
    {
        get => title;
        private set => SetProperty(ref title, value);
    }

    [DataMember]
    public string Message
    {
        get => message;
        private set => SetProperty(ref message, value);
    }

    [DataMember]
    public string Details
    {
        get => details;
        private set => SetProperty(ref details, value);
    }

    [DataMember]
    public string Facts
    {
        get => facts;
        private set => SetProperty(ref facts, value);
    }

    [DataMember]
    public string PassedFacts
    {
        get => passedFacts;
        private set => SetProperty(ref passedFacts, value);
    }

    /// <summary>What the picture is, when it is not the moment of the step.</summary>
    [DataMember]
    public string Notice
    {
        get => notice;
        private set => SetProperty(ref notice, value);
    }

    [DataMember]
    public string PassedNotice
    {
        get => passedNotice;
        private set => SetProperty(ref passedNotice, value);
    }

    [DataMember]
    public string DifferenceNotice
    {
        get => differenceNotice;
        private set => SetProperty(ref differenceNotice, value);
    }

    /// <summary>The path of the copy, or null.</summary>
    [DataMember]
    public string? Image
    {
        get => image;
        private set => SetProperty(ref image, value);
    }

    [DataMember]
    public string? PassedImage
    {
        get => passedImage;
        private set => SetProperty(ref passedImage, value);
    }

    [DataMember]
    public bool HasAttempt
    {
        get => hasAttempt;
        private set => SetProperty(ref hasAttempt, value);
    }

    [DataMember]
    public bool HasVideo
    {
        get => hasVideo;
        private set => SetProperty(ref hasVideo, value);
    }

    [DataMember]
    public bool HasPassed
    {
        get => hasPassed;
        private set => SetProperty(ref hasPassed, value);
    }

    /// <summary>True when the passed run has no picture, so the option would help the next time.</summary>
    [DataMember]
    public bool CanKeep
    {
        get => canKeep;
        private set => SetProperty(ref canKeep, value);
    }

    [DataMember]
    public bool CanRestart
    {
        get => canRestart;
        private set => SetProperty(ref canRestart, value);
    }

    /// <summary>True to mark the changed areas.</summary>
    [DataMember]
    public bool IsMarking
    {
        get => isMarking;
        set
        {
            if (SetProperty(ref isMarking, value))
            {
                _ = ShowAsync(movesTimeline: false);
            }
        }
    }

    [DataMember]
    public bool IsCleaning
    {
        get => isCleaning;
        private set => SetProperty(ref isCleaning, value);
    }

    [DataMember]
    public string CleanTotal
    {
        get => cleanTotal;
        private set => SetProperty(ref cleanTotal, value);
    }

    [DataMember]
    public AsyncCommand Select { get; }

    [DataMember]
    public AsyncCommand OpenFolder { get; }

    [DataMember]
    public AsyncCommand GoToStep { get; }

    [DataMember]
    public AsyncCommand GoToDefinition { get; }

    [DataMember]
    public AsyncCommand RunAgain { get; }

    [DataMember]
    public AsyncCommand CopySummary { get; }

    [DataMember]
    public AsyncCommand ShowFolder { get; }

    [DataMember]
    public AsyncCommand OpenPlayer { get; }

    /// <summary>Shows a picture with zoom. Without a parameter, it is the picture of the step.</summary>
    [DataMember]
    public AsyncCommand Enlarge { get; }

    [DataMember]
    public AsyncCommand KeepVideos { get; }

    [DataMember]
    public AsyncCommand Restart { get; }

    [DataMember]
    public AsyncCommand ListClean { get; }

    [DataMember]
    public AsyncCommand ChooseAll { get; }

    [DataMember]
    public AsyncCommand DeleteChosen { get; }

    [DataMember]
    public AsyncCommand CloseClean { get; }

    [DataMember]
    public EvidenceLabels Labels { get; } = new();

    /// <summary>The work on the picture that is still open. Tests wait for it.</summary>
    internal Task Showing { get; private set; } = Task.CompletedTask;

    /// <summary>Reads an attempt and shows the moment of its failure.</summary>
    public async Task OpenAsync(EvidenceRequest wanted, CancellationToken cancellationToken)
    {
        await shell.ShowEvidenceAsync(cancellationToken).ConfigureAwait(false);
        await ReadAsync(wanted, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The window is closed. The copies of the pictures go away.</summary>
    public void Hide()
    {
        Stop();
        (Image, PassedImage, current, passed) = (null, null, null, null);
        Pictures.Clear();
        service.Clear();
    }

    /// <summary>The window is open again.</summary>
    public Task ResumeAsync(CancellationToken cancellationToken) =>
        attempt is { } shown && Pictures.Count == 0 && Image is null ? ShowAllAsync(shown, cancellationToken) : Task.CompletedTask;

    public void Dispose()
    {
        Stop();
        service.Clear();
    }

    private void Stop()
    {
        lock (gate)
        {
            showing.Cancel();
        }
    }

    private async Task ReadAsync(EvidenceRequest wanted, CancellationToken cancellationToken)
    {
        Stop();
        EvidenceResult result = await service.ReadAsync(wanted, cancellationToken).ConfigureAwait(false);
        Rows.Clear();
        Pictures.Clear();
        (row, attempt, request) = (null, result.Attempt, wanted);
        (Image, PassedImage, current, passed) = (null, null, null, null);
        (Details, Facts, PassedFacts, Notice, PassedNotice, DifferenceNotice, selected) =
            (string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
        HasAttempt = attempt is not null;
        HasVideo = attempt?.VideoPath is not null;
        HasPassed = CanKeep = false;
        if (attempt is not { } found)
        {
            Title = string.Empty;
            Message = EvidenceTexts.Explain(result.Status);
            return;
        }

        // The project of the case can be unknown, so the same request keeps the case from now on.
        request = wanted with { CaseId = found.CaseId };
        Title = $"{found.CaseId}  {EvidenceTexts.Outcome(found.Outcome)}";
        Message = found.Steps.Count == 0 ? Strings.EvidenceNoSteps : string.Empty;
        Facts = EvidenceTexts.Facts(found);
        Length = EvidenceTimeline.LengthOf(found.Steps);
        comparison = await service.CompareAsync(request, cancellationToken).ConfigureAwait(false);
        HasPassed = comparison.Passed is not null;
        PassedFacts = comparison.Passed is { } other ? EvidenceTexts.Facts(other) : string.Empty;
        PassedNotice = EvidenceTexts.Passed(comparison);
        CanKeep = PassedNotice.Length > 0;
        IReadOnlyList<EvidencePair> pairs = HasPassed ? comparison.Pairs : [.. found.Steps.Select((_, index) => new EvidencePair(PairKind.Same, index, null))];
        Rows.AddRange(pairs.Select((pair, index) => new EvidenceRow(
            pair.Current is { } place ? found.Steps[place] : comparison.Passed!.Steps[pair.Passed!.Value], pair, HasPassed && comparison.FirstDifference == index, HasPassed)));
        selected = $"{found.FailedStep ?? 0}";
        RaiseNotifyPropertyChangedEvent(nameof(Selected));
        await ShowAllAsync(found, cancellationToken).ConfigureAwait(false);
    }

    private async Task ShowAllAsync(EvidenceAttempt found, CancellationToken cancellationToken)
    {
        foreach (EvidencePicture picture in found.Pictures)
        {
            if (await service.ReadPictureAsync(picture, cancellationToken).ConfigureAwait(false) is { } copy)
            {
                Pictures.Add(new PictureRow(picture, copy.Path));
            }
        }

        await ShowAsync(movesTimeline: true).ConfigureAwait(false);
    }

    /// <summary>A pair only has the index of a run that is there.</summary>
    private static EvidenceStep? StepOf(EvidenceAttempt? owner, int? index) => index is { } place ? owner!.Steps[place] : null;

    private EvidenceStep? Current(EvidenceRow? shown) => StepOf(attempt, shown?.Pair.Current);

    /// <summary>Shows the chosen step. A newer choice stops an older one, so a fast move of the timeline never waits.</summary>
    private Task ShowAsync(bool movesTimeline)
    {
        lock (gate)
        {
            row = Rows.FirstOrDefault(item => item.Key == selected);
            if (attempt is not { } shown)
            {
                return Task.CompletedTask;
            }

            EvidenceStep? step = Current(row);
            Details = step is not null ? EvidenceTexts.Details(step, shown)
                : StepOf(comparison.Passed, row?.Pair.Passed) is { } removed ? EvidenceTexts.Details(removed, comparison.Passed!)
                : string.Empty;
            if (movesTimeline && step?.OffsetMs is { } offset)
            {
                SetProperty(ref position, offset, nameof(Position));
            }

            Stop();
            showing = new CancellationTokenSource();
            Task work = ShowPicturesAsync(shown, step, row?.Pair.Passed, movesTimeline ? step?.OffsetMs : position, showing.Token);
            Showing = work;
            return work;
        }
    }

    private async Task ShowPicturesAsync(EvidenceAttempt shown, EvidenceStep? step, int? other, double? offset, CancellationToken cancellationToken)
    {
        try
        {
            (ShownPicture? first, string firstNotice) = await FindPictureAsync(shown, step, offset, setsLength: true, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            (current, Image, Notice) = (first, first?.Path, firstNotice);
            if (comparison.Passed is not { } passedRun)
            {
                return;
            }

            EvidenceStep? passedStep = StepOf(passedRun, other);
            (ShownPicture? second, string secondNotice) = passedStep is null
                ? (null, row?.Pair.Kind == PairKind.Added ? Strings.EvidenceOnlyHere : string.Empty)
                : await FindPictureAsync(passedRun, passedStep, passedStep.OffsetMs, setsLength: false, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            (passed, PassedImage) = (second, second?.Path);
            string reason = EvidenceTexts.Passed(comparison);
            PassedNotice = reason.Length > 0 ? reason : secondNotice;
            DifferenceNotice = await MarkAsync(shown, passedRun, first, second, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Another step is chosen, or the window is closed.
        }
        catch (Exception exception)
        {
            // Last barrier of a task that no command waits for.
            await shell.ReportAsync(exception, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>The moment in the recording. Without it, the closest picture, and the notice says so.</summary>
    private async Task<(ShownPicture? Picture, string Notice)> FindPictureAsync(
        EvidenceAttempt owner, EvidenceStep? step, double? offset, bool setsLength, CancellationToken cancellationToken)
    {
        string failure = string.Empty;
        if (owner.VideoPath is { } video && offset is { } moment)
        {
            try
            {
                (ShownPicture? frame, double? total) = await service.ReadFrameAsync(video, moment, cancellationToken).ConfigureAwait(false);
                if (setsLength && total is { } known && !cancellationToken.IsCancellationRequested)
                {
                    Length = known;
                }

                CanRestart = false;
                if (frame is not null)
                {
                    return (frame, string.Empty);
                }

                failure = Strings.EvidenceVideoUnreadable;
            }
            catch (HostUnavailableException exception)
            {
                failure = ScreenModel.Explain(exception) ?? Strings.EvidenceVideoUnreadable;
                CanRestart = exception.Failure == HostFailure.RestartLimitReached;
            }
        }

        EvidencePicture? nearest = step is null ? null : EvidenceTimeline.Nearest(owner.Pictures, step.Order);
        ShownPicture? picture = nearest is null ? null : await service.ReadPictureAsync(nearest, cancellationToken).ConfigureAwait(false);
        string text = picture is null ? Strings.EvidenceNoPicture
            : nearest!.Order == step!.Order ? string.Empty
            : UsageText.Format(Strings.EvidenceNearest, PictureRow.Describe(nearest));
        return (picture, failure.Length > 0 && text.Length > 0 ? failure + " " + text : failure + text);
    }

    private async Task<string> MarkAsync(
        EvidenceAttempt shown, EvidenceAttempt passedRun, ShownPicture? first, ShownPicture? second, CancellationToken cancellationToken)
    {
        if (!isMarking || first is null || second is null)
        {
            return isMarking ? Strings.EvidenceNoDifferencePicture : string.Empty;
        }

        if (EvidenceTimeline.OtherSize(shown, passedRun) is { } sizes)
        {
            return UsageText.Format(Strings.EvidenceOtherSize, sizes.Current.Width, sizes.Current.Height, sizes.Passed.Width, sizes.Passed.Height);
        }

        try
        {
            (ShownPicture? marked, double share) = await service.MarkAsync(first, second, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (marked is null)
            {
                return Strings.EvidenceOtherPictures;
            }

            (current, Image) = (marked, marked.Path);
            return UsageText.Format(Strings.EvidenceChangedShare, share);
        }
        catch (HostUnavailableException exception)
        {
            CanRestart = exception.Failure == HostFailure.RestartLimitReached;
            return ScreenModel.Explain(exception) ?? Strings.EvidenceVideoUnreadable;
        }
    }

    /// <summary>Opens an attempt of another computer or of the build server.</summary>
    private async Task ChooseFolderAsync(CancellationToken cancellationToken)
    {
        if (await shell.PickFolderAsync(cancellationToken).ConfigureAwait(false) is { } folder)
        {
            await ReadAsync(new EvidenceRequest(folder, null, await ChooseProjectAsync(cancellationToken).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<string?> ChooseProjectAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<string> projects = await shell.ListTestProjectsAsync(cancellationToken).ConfigureAwait(false);
        return projects.Count > 1 ? await shell.ChooseAsync(Strings.EvidenceProject, projects, cancellationToken).ConfigureAwait(false) : projects.FirstOrDefault();
    }

    private Task GoAsync(Func<EvidenceStep, SourcePosition?> place, CancellationToken cancellationToken)
    {
        EvidenceStep? step = Current(row) ?? StepOf(comparison.Passed, row?.Pair.Passed);
        return step is null ? Task.CompletedTask
            : place(step) is { } target ? shell.OpenAsync(target.Path, target.Line, target.Column, cancellationToken)
            : shell.TellAsync(Strings.EvidenceNoPlace, cancellationToken);
    }

    private Task RunAgainAsync(CancellationToken cancellationToken) => request switch
    {
        { ProjectFile: { } project, CaseId: { } id } => runs.StartAsync(new RunRequest { ProjectFile = project, CaseIds = [id] }, cancellationToken),
        _ => shell.TellAsync(Strings.EvidenceNoProject, cancellationToken),
    };

    private async Task EnlargeAsync(string key, CancellationToken cancellationToken)
    {
        (ShownPicture? picture, string description) = key switch
        {
            "" => (current, Details),
            "passed" => (passed, PassedFacts),
            _ when Pictures.FirstOrDefault(item => item.Key == key) is { } chosen =>
                (await service.ReadPictureAsync(chosen.Picture, cancellationToken).ConfigureAwait(false), chosen.Name),
            _ => (null, string.Empty),
        };
        if (picture is not null)
        {
            await shell.ShowPictureAsync(Title, description, picture.Png, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task KeepVideosAsync(CancellationToken cancellationToken)
    {
        await support.KeepVideosAsync(cancellationToken).ConfigureAwait(false);
        CanKeep = false;
        await shell.TellAsync(Strings.EvidenceKept, cancellationToken).ConfigureAwait(false);
    }

    private async Task RestartAsync(CancellationToken cancellationToken)
    {
        await service.RestartInspectorAsync(cancellationToken).ConfigureAwait(false);
        await ShowAsync(movesTimeline: true).ConfigureAwait(false);
    }

    private async Task ListCleanAsync(CancellationToken cancellationToken)
    {
        if ((request?.ProjectFile ?? await ChooseProjectAsync(cancellationToken).ConfigureAwait(false)) is not { } project)
        {
            Message = Strings.EvidenceNoProject;
            return;
        }

        cleanProject = project;
        await RefreshCleanAsync(cancellationToken).ConfigureAwait(false);
        IsCleaning = true;
    }

    private async Task RefreshCleanAsync(CancellationToken cancellationToken)
    {
        EvidenceList list = await service.ListAsync(cleanProject, cancellationToken).ConfigureAwait(false);
        CleanRows.Clear();
        CleanRows.AddRange(list.Items.Select(item => new CleanRow(item)));
        CleanTotal = UsageText.Format(Strings.EvidenceCleanTotal, list.Items.Count, EvidenceTexts.Size(list.Items.Sum(item => item.Bytes)));
    }

    private Task ChooseAllAsync()
    {
        bool isChosen = CleanRows.Any(item => !item.IsChosen);
        foreach (CleanRow item in CleanRows)
        {
            item.IsChosen = isChosen;
        }

        return Task.CompletedTask;
    }

    private async Task DeleteChosenAsync(CancellationToken cancellationToken)
    {
        EvidenceItem[] items = [.. CleanRows.Where(item => item.IsChosen).Select(item => item.Item)];
        if (items.Length == 0
            || !await shell.AskAsync(
                UsageText.Format(Strings.EvidenceCleanQuestion, items.Length, EvidenceTexts.Size(items.Sum(item => item.Bytes))),
                Strings.EvidenceDelete, Strings.CancelAction, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        DeleteEvidenceResult result = await service.DeleteAsync(
            new DeleteEvidenceRequest(cleanProject, [.. items.Select(item => item.Folder)]), cancellationToken).ConfigureAwait(false);
        await RefreshCleanAsync(cancellationToken).ConfigureAwait(false);
        if (result.Kept > 0)
        {
            await shell.TellAsync(UsageText.Format(Strings.EvidenceKeptFolders, result.Kept), cancellationToken).ConfigureAwait(false);
        }
    }

    private Task CloseCleanAsync()
    {
        IsCleaning = false;
        CleanRows.Clear();
        return Task.CompletedTask;
    }
}
