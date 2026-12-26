using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Cases;
using TalosStep.VisualStudio.Evidence;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Live;

/// <summary>What one line of the panel shows: a step of the feature, or a command below it.</summary>
/// <param name="Key">Stays the same during the attempt.</param>
/// <param name="Command">The command, or null for a step.</param>
/// <param name="Step">The step.</param>
/// <param name="State">The state to show.</param>
internal sealed record LiveNode(string Key, LiveCommand? Command, LiveStep Step, LiveState State);

/// <summary>One line of the panel.</summary>
[DataContract]
internal sealed class LiveRow : NotifyPropertyChangedObject
{
    private string mark = string.Empty;
    private string text = string.Empty;
    private string time = string.Empty;
    private string detail = string.Empty;
    private string name = string.Empty;

    public LiveRow(LiveNode node, DateTime utcNow)
    {
        Node = node;
        Key = node.Key;
        IsStep = node.Command is null;
        Margin = IsStep ? "0,4,0,0" : "24,0,0,0";
        Keyword = IsStep ? node.Step.Keyword : string.Empty;
        Update(node, utcNow);
    }

    public LiveNode Node { get; private set; }

    [DataMember]
    public string Key { get; }

    [DataMember]
    public bool IsStep { get; }

    [DataMember]
    public string Margin { get; }

    [DataMember]
    public string Keyword { get; }

    /// <summary>A symbol. <see cref="Name"/> says the same in words.</summary>
    [DataMember]
    public string Mark
    {
        get => mark;
        private set => SetProperty(ref mark, value);
    }

    [DataMember]
    public string Text
    {
        get => text;
        private set => SetProperty(ref text, value);
    }

    [DataMember]
    public string Time
    {
        get => time;
        private set => SetProperty(ref time, value);
    }

    /// <summary>For a command, if it runs once or repeats. For a failure, the reason.</summary>
    [DataMember]
    public string Detail
    {
        get => detail;
        private set => SetProperty(ref detail, value);
    }

    /// <summary>The whole line for a screen reader. It has no running time, because that would be read again and again.</summary>
    [DataMember]
    public string Name
    {
        get => name;
        private set => SetProperty(ref name, value);
    }

    public void Update(LiveNode node, DateTime utcNow)
    {
        Node = node;
        Mark = node.State switch
        {
            LiveState.Passed => "\u2713",
            LiveState.Failed => "\u2717",
            LiveState.Running => "\u25B6",
            LiveState.Unknown => "?",
            _ => "\u00B7",
        };
        Text = node.Command is { } command ? LiveTexts.Command(command) : node.Step.Keyword.Length == 0 ? Strings.LiveOther : node.Step.Text;
        Detail = node.Command is not { } item ? string.Empty
            : item.Failure is { } failure ? LiveTexts.Failure(failure)
            : item.IsCheck ? Strings.LiveCheck : Strings.LiveAction;
        string state = node.State switch
        {
            LiveState.Passed => Strings.Passed,
            LiveState.Failed => Strings.Failed,
            LiveState.Running => Strings.LiveRunning,
            LiveState.Unknown => Strings.LiveUnknown,
            _ => Strings.NotRun,
        };
        Name = string.Join(", ", new[] { $"{Keyword} {Text}".Trim(), state, Detail }.Where(part => part.Length != 0));
        Tick(utcNow);
    }

    /// <summary>Only changes the time.</summary>
    public void Tick(DateTime utcNow) => Time = Node switch
    {
        { State: LiveState.NotRun } => Strings.NotRun,
        { Command: { } command } => LiveTexts.Time(command with { State = Node.State }, utcNow),
        { State: LiveState.Running, Step.Commands: [.., var last] commands } =>
            LiveTexts.Seconds(commands.SkipLast(1).Sum(item => item.DurationMs) + LiveTexts.Since(last.StartedUtc, utcNow)),
        _ => LiveTexts.Seconds(Node.Step.DurationMs),
    };
}

/// <summary>One process or wait of the lifecycle. It has no command to end the process, because its ID may belong to another one now.</summary>
[DataContract]
internal sealed class ProcessRow(LiveProcess process)
{
    [DataMember]
    public string Name { get; } = process.FileName ?? Strings.LiveWait;

    [DataMember]
    public string State { get; } = LiveTexts.State(process);

    [DataMember]
    public string Facts { get; } = LiveTexts.Facts(process);

    /// <summary>Says if this is the first failure or a later one.</summary>
    [DataMember]
    public string Rank { get; } = !process.IsFailure ? string.Empty : process.IsFirstFailure ? Strings.LiveFirstFailure : Strings.LiveLaterFailure;

    [DataMember]
    public bool IsCause { get; } = process.IsFirstFailure;

    [DataMember]
    public string Explanation { get; } = LiveTexts.Cause(process.Cause) ?? (process.IsFailure && process.State != "ExitUnconfirmed" ? LiveTexts.Failure(process.State) : string.Empty);
}

/// <summary>One column of the lifecycle.</summary>
[DataContract]
internal sealed class PhaseColumn(LifecyclePhase phase) : NotifyPropertyChangedObject
{
    private IReadOnlyList<LiveProcess> shown = [];
    private string empty = string.Empty;

    [DataMember]
    public string Title { get; } = Strings.Get("Phase" + phase);

    [DataMember]
    public ObservableList<ProcessRow> Rows { get; } = [];

    /// <summary>A sentence when there is no line.</summary>
    [DataMember]
    public string Empty
    {
        get => empty;
        private set => SetProperty(ref empty, value);
    }

    public void Show(IReadOnlyList<LiveProcess> processes)
    {
        LiveProcess[] own = [.. processes.Where(item => item.Phase == phase)];
        if (!own.SequenceEqual(shown))
        {
            Rows.Clear();
            Rows.AddRange(own.Select(item => new ProcessRow(item)));
            shown = own;
        }

        bool isBlocked = phase == LifecyclePhase.Application && processes.Any(item => item is { Phase: LifecyclePhase.Before, IsFailure: true });
        Empty = own.Length > 0 ? string.Empty : Strings.Get(isBlocked ? "PhaseApplicationBlocked" : $"Phase{phase}Empty");
    }
}

/// <summary>The panel that follows a run step by step.</summary>
[DataContract]
internal sealed class LiveModel : NotifyPropertyChangedObject, IDisposable
{
    private static readonly TimeSpan _interval = TimeSpan.FromMilliseconds(100);

    private readonly object gate = new();
    private readonly RunCenter runs;
    private readonly IShell shell;
    private readonly Func<DateTime> utcNow;
    private readonly Timer timer;
    private readonly Dictionary<string, LiveCase> cases = new(StringComparer.OrdinalIgnoreCase);
    private string runId = string.Empty;
    private string? projectFile;
    private bool isOver;
    private bool isPinned;
    private string selected = string.Empty;
    private string state = string.Empty;
    private string message = Strings.LiveNothing;
    private string cause = string.Empty;
    private bool hasEvidence;

    /// <summary>The container creates it.</summary>
    public LiveModel(RunCenter runs, IShell shell, EvidenceModel evidence)
        : this(runs, shell, evidence, () => DateTime.UtcNow)
    {
    }

    internal LiveModel(RunCenter runs, IShell shell, EvidenceModel evidence, Func<DateTime> utcNow)
    {
        this.runs = runs;
        this.shell = shell;
        this.utcNow = utcNow;
        timer = new Timer(_ => Tick(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        ExclusiveCommand opening = new(shell);
        Open = opening.Create(OpenAsync);
        OpenEvidence = opening.Create(token => Current?.EvidenceFolder is { } folder
            ? evidence.OpenAsync(new EvidenceRequest(folder, Current.CaseId, projectFile), token)
            : Task.CompletedTask);
        Stop = new ExclusiveCommand(shell).Create(runs.StopAsync);
        runs.LiveChanged += Receive;
        runs.Changed += OnRunChanged;
    }

    [DataMember]
    public ObservableList<FilterChoice> Cases { get; } = [];

    /// <summary>The ID of the case. After the user chooses one, the panel stays there until the next run.</summary>
    [DataMember]
    public string Selected
    {
        get => selected;
        set
        {
            // The list sends null while its items change.
            if (value is not null && SetProperty(ref selected, value))
            {
                lock (gate)
                {
                    isPinned = true;
                    Show();
                }
            }
        }
    }

    [DataMember]
    public string State
    {
        get => state;
        private set => SetProperty(ref state, value);
    }

    [DataMember]
    public string Message
    {
        get => message;
        private set => SetProperty(ref message, value);
    }

    /// <summary>What to do about the failure that ended the attempt.</summary>
    [DataMember]
    public string Cause
    {
        get => cause;
        private set => SetProperty(ref cause, value);
    }

    [DataMember]
    public bool HasEvidence
    {
        get => hasEvidence;
        private set => SetProperty(ref hasEvidence, value);
    }

    [DataMember]
    public ObservableList<LiveRow> Rows { get; } = [];

    [DataMember]
    public IReadOnlyList<PhaseColumn> Phases { get; } = [.. Enum.GetValues<LifecyclePhase>().Select(phase => new PhaseColumn(phase))];

    /// <summary>Opens the line of a step or the definition of a command.</summary>
    [DataMember]
    public AsyncCommand Open { get; }

    [DataMember]
    public AsyncCommand OpenEvidence { get; }

    [DataMember]
    public AsyncCommand Stop { get; }

    [DataMember]
    public string CaseText { get; } = Strings.LiveCase;

    [DataMember]
    public string StepsText { get; } = Strings.LiveSteps;

    [DataMember]
    public string StopText { get; } = Strings.StopAction;

    [DataMember]
    public string OpenEvidenceText { get; } = Strings.LiveOpenEvidence;

    private LiveCase? Current => cases.GetValueOrDefault(selected);

    /// <summary>Moves the clock of the step that runs. No other process is asked.</summary>
    public void Tick()
    {
        lock (gate)
        {
            foreach (LiveRow row in Rows.Where(row => row.Node.State == LiveState.Running))
            {
                row.Tick(utcNow());
            }
        }
    }

    public void Dispose()
    {
        runs.LiveChanged -= Receive;
        runs.Changed -= OnRunChanged;
        timer.Dispose();
    }

    private void Receive(LiveCase item)
    {
        lock (gate)
        {
            if (item.RunId != runId)
            {
                // Runs never overlap, so another ID is the next run.
                (runId, isOver, isPinned) = (item.RunId, false, false);
                projectFile = runs.Open.FirstOrDefault(run => run.Id == item.RunId)?.ProjectFile;
                cases.Clear();
                Cases.Clear();
            }

            if (!cases.ContainsKey(item.CaseId))
            {
                Cases.Add(new FilterChoice(item.CaseId, $"{item.CaseId}  {item.Title}"));
            }

            cases[item.CaseId] = item;
            bool isActive = item is { View: LiveView.Live, IsFinished: false };
            if (Current is null || (!isPinned && isActive && item.CaseId != selected && !IsActive(Current)))
            {
                selected = item.CaseId;
                RaiseNotifyPropertyChangedEvent(nameof(Selected));
            }

            if (item.CaseId.Equals(selected, StringComparison.OrdinalIgnoreCase))
            {
                Show();
            }
        }
    }

    /// <summary>The framework checks the files of the attempt first. When one is wrong it starts nothing and writes no evidence.</summary>
    private static bool FailedBeforeLaunch(LiveCase item) =>
        item is { Outcome: CaseOutcome.Failed, EvidenceFolder: null, Processes.Count: 0 } && item.Steps.All(step => step.Commands.Count == 0);

    private static bool IsActive(LiveCase item) => item is { View: LiveView.Live, IsFinished: false };

    private void OnRunChanged(RunInfo run)
    {
        lock (gate)
        {
            if (run.Id == runId)
            {
                projectFile = run.ProjectFile;
                // A helper process that is gone sends nothing more, so nothing can still be running.
                isOver = run.State == RunState.Finished;
                Show();
            }
        }
    }

    private void Show()
    {
        if (Current is not { } item)
        {
            return;
        }

        bool isDone = item.IsFinished || isOver;
        List<LiveNode> nodes = [];
        for (int index = 0; index < item.Steps.Count; index++)
        {
            LiveStep step = item.Steps[index];
            nodes.Add(new LiveNode($"{index}", null, step, StateOf(step.State)));
            nodes.AddRange(step.Commands.Select(command => new LiveNode($"{index}.{command.Order}", command, step, StateOf(command.State))));
        }

        DateTime now = utcNow();
        RowSync.Apply(Rows, nodes, row => row.Key + "|" + row.Node.Step.Text, node => node.Key + "|" + node.Step.Text, node => new LiveRow(node, now), (row, node) => row.Update(node, now));
        foreach (PhaseColumn column in Phases)
        {
            column.Show(item.Processes);
        }

        State = item.Outcome is { } outcome && isDone ? UsageText.Name(outcome)
            : isOver ? Strings.UnknownResult
            : item.View == LiveView.Waiting && runs.StateOf(item.CaseId) is { } waiting ? UsageText.Of(waiting)
            : Strings.LiveRunning;
        Message = LiveTexts.View(item is { View: LiveView.Live or LiveView.Waiting, IsFinished: false } && isOver ? item with { View = LiveView.Lost } : item, isDone);
        Cause = LiveTexts.Cause(item.Cause) ?? (isDone && FailedBeforeLaunch(item) ? Strings.LiveNotLaunched : string.Empty);
        HasEvidence = item is { Outcome: not (null or CaseOutcome.Passed), EvidenceFolder: not null };
        TimeSpan next = nodes.Any(node => node.State == LiveState.Running) ? _interval : Timeout.InfiniteTimeSpan;
        timer.Change(next, next);

        LiveState StateOf(LiveState known) => known == LiveState.Running && isDone ? LiveState.Unknown : known;
    }

    private Task OpenAsync(string key, CancellationToken cancellationToken)
    {
        LiveNode? node;
        lock (gate)
        {
            node = Rows.FirstOrDefault(row => row.Key == key)?.Node;
        }

        return node switch
        {
            { Command: null, Step.Position: { } place } => shell.OpenAsync(place.Path, place.Line, place.Column, cancellationToken),
            { Command: not null, Step.Definition: { } place } => shell.OpenAsync(place.Path, place.Line, place.Column, cancellationToken),
            { Command: not null } => shell.TellAsync(Strings.LiveNoDefinition, cancellationToken),
            _ => Task.CompletedTask,
        };
    }
}
