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

/// <summary>One recorded command.</summary>
[DataContract]
internal sealed class RecordedRow(RecordedStep step)
{
    [DataMember]
    public string Key { get; } = $"{step.Number}";

    [DataMember]
    public string Text { get; } = $"{step.Number}. {step.Command} {ScreenTexts.Selector(step.Selector, step.Scopes)}";

    /// <summary>A typed text is not shown until the user includes it.</summary>
    [DataMember]
    public string Value { get; } = step.IsSecret ? Strings.RecorderSecret
        : step.NeedsValue ? Strings.RecorderValueHidden
        : step.Argument ?? string.Empty;

    [DataMember]
    public bool CanInclude { get; } = step is { NeedsValue: true, IsSecret: false };
}

/// <summary>The recorder window. The inspector only observes the application, and this class turns the result into a test.</summary>
[DataContract]
internal sealed class RecorderModel : ScreenModel, IDisposable
{
    private static readonly TestCommand[] _checks =
        [TestCommand.ShouldDisplay, TestCommand.ShouldNotDisplay, TestCommand.ShouldHaveValue, TestCommand.ShouldBeEnabled];

    private readonly object gate = new();
    private readonly TimeSpan interval;
    private CancellationTokenSource? watch;
    private CancellationTokenSource? picking;
    private RecordingState state = new(false, [], []);
    private SourcePosition? target;
    private string notice = string.Empty;
    private string check = nameof(TestCommand.ShouldDisplay);
    private string style = nameof(TestStyle.Fluent);
    private string caseId = string.Empty;
    private string title = string.Empty;
    private string recorded = string.Empty;
    private string code = string.Empty;
    private string definitions = string.Empty;
    private string reused = string.Empty;
    private bool isRecording;
    private bool isPicking;
    private bool hasPreview;

    /// <summary>Visual Studio creates it.</summary>
    public RecorderModel(InspectorService service, IShell shell, LastCaret caret)
        : this(service, shell, caret, TimeSpan.FromMilliseconds(500))
    {
    }

    /// <summary>A test gives a shorter interval.</summary>
    internal RecorderModel(InspectorService service, IShell shell, LastCaret caret, TimeSpan interval)
        : base(service, shell, caret)
    {
        this.interval = interval;
        Start = Create(StartAsync);
        Stop = Create(StopAsync);
        AddCheck = Create(AddCheckAsync);
        StopPicking = new AsyncCommand((_, _) => picking?.CancelAsync() ?? Task.CompletedTask);
        Include = Create(IncludeAsync);
        Write = Create(WriteAsync);
        Insert = Create(InsertAsync);
    }

    [DataMember]
    public ObservableList<RecordedRow> Steps { get; } = [];

    /// <summary>What the person may have to add by hand.</summary>
    [DataMember]
    public ObservableList<string> Doubts { get; } = [];

    /// <summary>Always visible while it records, with the only window that it watches.</summary>
    [DataMember]
    public string Notice
    {
        get => notice;
        private set => SetProperty(ref notice, value);
    }

    [DataMember]
    public bool IsRecording
    {
        get => isRecording;
        private set => SetProperty(ref isRecording, value);
    }

    [DataMember]
    public bool IsPicking
    {
        get => isPicking;
        private set => SetProperty(ref isPicking, value);
    }

    [DataMember]
    public string Check
    {
        get => check;
        set => SetProperty(ref check, value ?? check);
    }

    [DataMember]
    public string Style
    {
        get => style;
        set => SetProperty(ref style, value ?? style);
    }

    [DataMember]
    public string CaseId
    {
        get => caseId;
        set => SetProperty(ref caseId, value ?? string.Empty);
    }

    [DataMember]
    public string Title
    {
        get => title;
        set => SetProperty(ref title, value ?? string.Empty);
    }

    /// <summary>The method or the scenario. The user can change it.</summary>
    [DataMember]
    public string Code
    {
        get => code;
        set => SetProperty(ref code, value ?? string.Empty);
    }

    /// <summary>The new step definitions. The user can change them.</summary>
    [DataMember]
    public string Definitions
    {
        get => definitions;
        set => SetProperty(ref definitions, value ?? string.Empty);
    }

    [DataMember]
    public string Reused
    {
        get => reused;
        private set => SetProperty(ref reused, value);
    }

    [DataMember]
    public bool HasPreview
    {
        get => hasPreview;
        private set => SetProperty(ref hasPreview, value);
    }

    [DataMember]
    public IReadOnlyList<FilterChoice> Checks { get; } = [.. _checks.Select(item => new FilterChoice($"{item}", $"{item}"))];

    [DataMember]
    public IReadOnlyList<FilterChoice> Styles { get; } =
        [new(nameof(TestStyle.Fluent), Strings.RecorderFluent), new(nameof(TestStyle.Gherkin), "Gherkin")];

    [DataMember]
    public AsyncCommand Start { get; }

    [DataMember]
    public AsyncCommand Stop { get; }

    [DataMember]
    public AsyncCommand AddCheck { get; }

    [DataMember]
    public AsyncCommand StopPicking { get; }

    [DataMember]
    public AsyncCommand Include { get; }

    [DataMember]
    public AsyncCommand Write { get; }

    [DataMember]
    public AsyncCommand Insert { get; }

    [DataMember]
    public string StartText { get; } = Strings.RecorderStart;

    [DataMember]
    public string StopText { get; } = Strings.StopAction;

    [DataMember]
    public string AddCheckText { get; } = Strings.RecorderAddCheck;

    [DataMember]
    public string PickingText { get; } = Strings.InspectorPicking;

    [DataMember]
    public string CancelText { get; } = Strings.CancelAction;

    [DataMember]
    public string IncludeText { get; } = Strings.RecorderInclude;

    [DataMember]
    public string StepsText { get; } = Strings.RecorderSteps;

    [DataMember]
    public string DoubtsText { get; } = Strings.RecorderDoubts;

    [DataMember]
    public string StyleText { get; } = Strings.RecorderStyle;

    [DataMember]
    public string CaseIdText { get; } = Strings.RecorderCaseId;

    [DataMember]
    public string TitleText { get; } = Strings.RecorderTitleLabel;

    [DataMember]
    public string WriteText { get; } = Strings.RecorderWrite;

    [DataMember]
    public string CodeText { get; } = Strings.RecorderCode;

    [DataMember]
    public string DefinitionsText { get; } = Strings.RecorderDefinitions;

    [DataMember]
    public string InsertText { get; } = Strings.RecorderInsert;

    /// <inheritdoc/>
    public void Dispose() => StopWatching();

    /// <inheritdoc/>
    protected override void OnFailed()
    {
        // The steps that were already read stay, so the user can still use them.
        if (Message == Strings.RecorderLost || Message == Strings.ScreenStalled || Message == Strings.ScreenGone)
        {
            StopWatching();
        }
    }

    private async Task StartAsync(CancellationToken cancellationToken)
    {
        if (Window() is not { } window)
        {
            return;
        }

        recorded = Known.First(item => item.Id == window).Title;
        RecordingState first = await Service.InvokeAsync<RecordingState>(
            ProtocolInfo.StartRecordingMethod, new StartRecordingRequest(window, Masks), cancellationToken).ConfigureAwait(false);
        StopWatching();
        (Code, Definitions, Reused, HasPreview) = (string.Empty, string.Empty, string.Empty, false);
        Show(first);
        CancellationTokenSource source = new();
        watch = source;
        (IsRecording, Notice) = (true, UsageText.Format(Strings.RecorderNotice, recorded));
        _ = WatchAsync(source.Token);
    }

    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
                Show(await Service.InvokeAsync<RecordingState>(ProtocolInfo.ReadRecordingMethod, new EmptyRequest(), cancellationToken).ConfigureAwait(false));
            }
        }
        catch (OperationCanceledException)
        {
            // The recording ended.
        }
        catch (HostUnavailableException exception)
        {
            Message = Explain(exception) ?? Strings.RecorderLost;
            StopWatching();
        }
    }

    private async Task StopAsync(CancellationToken cancellationToken)
    {
        if (!IsRecording)
        {
            return;
        }

        StopWatching();
        Show(await Service.InvokeAsync<RecordingState>(ProtocolInfo.StopRecordingMethod, new EmptyRequest(), cancellationToken).ConfigureAwait(false));
        Message = state.Steps.Count == 0 ? Strings.EditNothingRecorded : state.HasCheck ? string.Empty : Strings.RecorderNoCheck;
    }

    private void StopWatching()
    {
        // The token stays usable for the last reading, so the source is only cancelled.
        Interlocked.Exchange(ref watch, null)?.Cancel();
        (IsRecording, Notice) = (false, string.Empty);
    }

    private async Task AddCheckAsync(CancellationToken cancellationToken)
    {
        if (!IsRecording || Window() is not { } window)
        {
            Message = Strings.RecorderStartFirst;
            return;
        }

        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        (picking, IsPicking) = (source, true);
        try
        {
            PickResult picked = await Service.InvokeAsync<PickResult>(ProtocolInfo.PickMethod, new ScreenWindowRequest(window), source.Token).ConfigureAwait(false);
            if (picked.Control is { } control)
            {
                Show(await Service.InvokeAsync<RecordingState>(
                    ProtocolInfo.AddCheckMethod, new AddCheckRequest(control, Enum.Parse<TestCommand>(Check)), cancellationToken).ConfigureAwait(false));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The user cancelled the choice.
        }
        finally
        {
            (picking, IsPicking) = (null, false);
        }
    }

    private async Task IncludeAsync(string key, CancellationToken cancellationToken)
    {
        RecordedStep included = await Service.InvokeAsync<RecordedStep>(
            ProtocolInfo.IncludeValueMethod, new RecordedStepRequest(int.Parse(key, System.Globalization.CultureInfo.InvariantCulture)), cancellationToken).ConfigureAwait(false);
        Show(state with { Steps = [.. state.Steps.Select(step => step.Number == included.Number ? included : step)] });
    }

    private async Task WriteAsync(CancellationToken cancellationToken)
    {
        TestStyle chosen = Enum.Parse<TestStyle>(Style);
        SourcePosition? place = chosen == TestStyle.Fluent
            ? Place(".cs", Strings.InspectorNoCursor)
            : Place(".feature", Strings.RecorderNoFeature);
        if (place is null)
        {
            return;
        }

        WriteTestResult result = await Service.InvokeHostAsync<WriteTestResult>(
            ProtocolInfo.WriteTestMethod,
            new WriteTestRequest { Path = place.Path, Style = chosen, CaseId = CaseId, Title = Title, Window = recorded, Steps = state.Steps },
            cancellationToken).ConfigureAwait(false);
        (Code, Definitions, HasPreview) = (result.Code, result.Definitions, result.Refusal == EditRefusal.None);
        Reused = result.Reused.Count == 0 ? string.Empty : UsageText.Format(Strings.RecorderReused, string.Join(Environment.NewLine, result.Reused));
        target = place;
        Message = result.Refusal != EditRefusal.None ? ScreenTexts.Explain(result.Refusal) : state.HasCheck ? string.Empty : Strings.RecorderNoCheck;
    }

    private async Task InsertAsync(CancellationToken cancellationToken)
    {
        if (!HasPreview || target is not { } place)
        {
            return;
        }

        EditResult result = await Service.InvokeHostAsync<EditResult>(
            ProtocolInfo.InsertTestMethod, new InsertTestRequest(place.Path, place.Line, Enum.Parse<TestStyle>(Style), Code, Definitions), cancellationToken)
            .ConfigureAwait(false);

        // A second click would add the same test again.
        HasPreview = !await ApplyAsync(result, cancellationToken).ConfigureAwait(false);
    }

    private void Show(RecordingState next)
    {
        lock (gate)
        {
            if (!next.Steps.SequenceEqual(state.Steps, StepComparer.Instance))
            {
                Steps.Clear();
                Steps.AddRange(next.Steps.Select(step => new RecordedRow(step)));
            }

            if (!next.Doubts.SequenceEqual(state.Doubts))
            {
                Doubts.Clear();
                Doubts.AddRange(next.Doubts.Select(doubt => $"{doubt.Command} {doubt.Control}: {ScreenTexts.Explain(doubt.Reason)}"));
            }

            state = next;
        }
    }

    /// <summary>Two answers have different lists with the same scopes, and records compare lists by reference.</summary>
    private sealed class StepComparer : IEqualityComparer<RecordedStep>
    {
        public static readonly StepComparer Instance = new();

        public bool Equals(RecordedStep? x, RecordedStep? y) =>
            x is not null && y is not null && x.Scopes.SequenceEqual(y.Scopes) && x with { Scopes = y.Scopes } == y;

        public int GetHashCode(RecordedStep obj) => obj.Number;
    }
}
