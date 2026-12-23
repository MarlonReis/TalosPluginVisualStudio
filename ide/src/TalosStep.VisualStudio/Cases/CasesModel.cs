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
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Cases;

/// <summary>One item of a filter.</summary>
[DataContract]
internal sealed record FilterChoice([property: DataMember] string Value, [property: DataMember] string Text);

/// <summary>One line of the panel. The same object stays while its case exists, so the list keeps the selection and the position.</summary>
[DataContract]
internal sealed class CaseRow : NotifyPropertyChangedObject
{
    private string text = string.Empty;
    private string tags = string.Empty;
    private string result = string.Empty;
    private string mark = string.Empty;
    private string expander = string.Empty;
    private string runName = string.Empty;

    public CaseRow(CaseNode node, RunState? state)
    {
        Node = node;
        Key = node.Key;
        Margin = $"{node.Level * 16},0,0,0";
        IsGroup = node.IsGroup;
        Update(node, state);
    }

    public CaseNode Node { get; private set; }

    [DataMember]
    public string Key { get; }

    /// <summary>The space before the text, in the format of WPF.</summary>
    [DataMember]
    public string Margin { get; }

    [DataMember]
    public bool IsGroup { get; }

    [DataMember]
    public string Text
    {
        get => text;
        private set => SetProperty(ref text, value);
    }

    [DataMember]
    public string Tags
    {
        get => tags;
        private set => SetProperty(ref tags, value);
    }

    /// <summary>The last result, or what the run is doing now.</summary>
    [DataMember]
    public string Result
    {
        get => result;
        private set => SetProperty(ref result, value);
    }

    /// <summary>A symbol for the result. The text next to it says the same.</summary>
    [DataMember]
    public string Mark
    {
        get => mark;
        private set => SetProperty(ref mark, value);
    }

    [DataMember]
    public string Expander
    {
        get => expander;
        private set => SetProperty(ref expander, value);
    }

    /// <summary>The name of the line for a screen reader.</summary>
    [DataMember]
    public string RunName
    {
        get => runName;
        private set => SetProperty(ref runName, value);
    }

    public void Update(CaseNode node, RunState? state)
    {
        Node = node;
        Text = node.Text;
        Tags = node.Tags;
        Expander = !node.IsGroup ? string.Empty : node.IsExpanded ? "\u25BE" : "\u25B8";
        Result = state is { } running ? UsageText.Of(running)
            : node.Note ?? (node.IsGroup ? UsageText.Outcomes(node.Results.Select(item => item?.Outcome)) : UsageText.Of(node.Results[0]));
        Mark = state is not null ? "\u25B6" : node.Note is not null ? "!" : MarkOf(node);
        RunName = $"{Text}, {Result}";
    }

    private static string MarkOf(CaseNode node)
    {
        CaseResult[] results = [.. node.Results.OfType<CaseResult>()];
        return results.Any(item => item.Outcome is CaseOutcome.Failed or CaseOutcome.BuildFailed) ? "\u2717"
            : results.Any(item => item.Outcome is CaseOutcome.Cancelled or CaseOutcome.NotFound or CaseOutcome.Unknown) ? "?"
            : results.Length < node.Results.Count || results.Length == 0 ? string.Empty
            : results.Any(item => item.Outcome == CaseOutcome.Skipped) ? "\u2013"
            : "\u2713";
    }
}

/// <summary>The panel with every case of the solution.</summary>
[DataContract]
internal sealed class CasesModel : NotifyPropertyChangedObject, IDisposable
{
    private static readonly TimeSpan _pause = TimeSpan.FromMilliseconds(500);

    private readonly object gate = new();
    private readonly CaseSource source;
    private readonly RunCenter runs;
    private readonly IShell shell;
    private readonly OpenDocuments documents;
    private readonly DelayedAction refresh;
    private readonly HashSet<string> closed = new(StringComparer.Ordinal);
    private IReadOnlyList<ProjectCases> projects = [];
    private string search = string.Empty;
    private string tag = string.Empty;
    private string resultFilter = nameof(ResultFilter.All);
    private string totals = string.Empty;
    private string message = string.Empty;
    private CaseRow? selected;
    private bool isVisible;
    private int loads;

    public CasesModel(CaseSource source, RunCenter runs, IShell shell, OpenDocuments documents, IExtensionLog log)
    {
        this.source = source;
        this.runs = runs;
        this.shell = shell;
        this.documents = documents;
        refresh = new DelayedAction(LoadAsync, _pause, log);
        documents.Changed += RequestRefresh;
        runs.Changed += OnRunChanged;
        ExclusiveCommand starting = new(shell);
        ExclusiveCommand stopping = new(shell);
        ExclusiveCommand reading = new(shell);
        ExclusiveCommand opening = new(shell);
        Run = starting.Create((key, token) => StartAsync(key, isDebug: false, token));
        Debug = starting.Create((key, token) => StartAsync(key, isDebug: true, token));
        RunShown = starting.Create(token => source.RunAsync(projects, Query, Strings.CasesNone, token));
        RunFailed = starting.Create(source.RunFailedAsync);
        RunAll = starting.Create(source.RunAllAsync);
        Stop = stopping.Create(runs.StopAsync);
        Refresh = reading.Create(LoadAsync);
        Open = opening.Create((key, token) => Find(key)?.Node.Place is { } place ? shell.OpenAsync(place.Path, place.Line, place.Column, token) : Task.CompletedTask);
        Toggle = new AsyncCommand((key, _) =>
        {
            ToggleGroup(key as string ?? string.Empty);
            return Task.CompletedTask;
        });
    }

    [DataMember]
    public ObservableList<CaseRow> Rows { get; } = [];

    [DataMember]
    public CaseRow? Selected
    {
        get => selected;
        set => SetProperty(ref selected, value);
    }

    [DataMember]
    public string Search
    {
        get => search;
        set
        {
            if (SetProperty(ref search, value))
            {
                Show();
            }
        }
    }

    [DataMember]
    public string Tag
    {
        get => tag;
        set
        {
            // The list sends null while its items change.
            if (value is not null && SetProperty(ref tag, value))
            {
                Show();
            }
        }
    }

    [DataMember]
    public string ResultFilterValue
    {
        get => resultFilter;
        set
        {
            if (value is not null && SetProperty(ref resultFilter, value))
            {
                Show();
            }
        }
    }

    [DataMember]
    public ObservableList<FilterChoice> Tags { get; } = [new(string.Empty, Strings.CasesAllTags)];

    [DataMember]
    public IReadOnlyList<FilterChoice> ResultFilters { get; } =
    [
        new(nameof(ResultFilter.All), Strings.CasesAllResults),
        new(nameof(ResultFilter.Passed), Strings.Passed),
        new(nameof(ResultFilter.Failed), Strings.Failed),
        new(nameof(ResultFilter.Skipped), Strings.Skipped),
        new(nameof(ResultFilter.NotRun), Strings.NotRun),
        new(nameof(ResultFilter.Outdated), Strings.CasesOutdated),
    ];

    [DataMember]
    public string Totals
    {
        get => totals;
        private set => SetProperty(ref totals, value);
    }

    /// <summary>A note above the list, or empty.</summary>
    [DataMember]
    public string Message
    {
        get => message;
        private set => SetProperty(ref message, value);
    }

    [DataMember]
    public AsyncCommand Run { get; }

    [DataMember]
    public AsyncCommand Debug { get; }

    [DataMember]
    public AsyncCommand Open { get; }

    [DataMember]
    public AsyncCommand Toggle { get; }

    [DataMember]
    public AsyncCommand RunShown { get; }

    [DataMember]
    public AsyncCommand RunFailed { get; }

    [DataMember]
    public AsyncCommand RunAll { get; }

    [DataMember]
    public AsyncCommand Stop { get; }

    [DataMember]
    public AsyncCommand Refresh { get; }

    [DataMember]
    public string RunText { get; } = Strings.RunAction;

    [DataMember]
    public string DebugText { get; } = Strings.DebugAction;

    [DataMember]
    public string OpenText { get; } = Strings.CasesOpen;

    [DataMember]
    public string ToggleText { get; } = Strings.CasesExpand;

    [DataMember]
    public string RunShownText { get; } = Strings.CasesRunShown;

    [DataMember]
    public string RunFailedText { get; } = Strings.CasesRunFailed;

    [DataMember]
    public string RunAllText { get; } = Strings.CasesRunAll;

    [DataMember]
    public string StopText { get; } = Strings.StopAction;

    [DataMember]
    public string RefreshText { get; } = Strings.CasesRefresh;

    /// <summary>Name of the list for a screen reader.</summary>
    [DataMember]
    public string ListText { get; } = Strings.CasesTitle;

    [DataMember]
    public string SearchText { get; } = Strings.CasesSearch;

    [DataMember]
    public string TagText { get; } = Strings.CasesTag;

    [DataMember]
    public string ResultText { get; } = Strings.CasesResult;

    private CaseQuery Query => new(search.Trim(), tag, Enum.Parse<ResultFilter>(resultFilter));

    /// <summary>The panel only reads the solution while the user can see it.</summary>
    public void SetVisible(bool value)
    {
        isVisible = value;
        RequestRefresh();
    }

    /// <summary>Reads the cases again. The answer of an older request never replaces a newer one.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        int load = Interlocked.Increment(ref loads);
        IReadOnlyList<ProjectCases> loaded = await source.LoadAsync(cancellationToken).ConfigureAwait(false);
        lock (gate)
        {
            if (load != loads)
            {
                return;
            }

            projects = loaded;
            string[] names = [.. CaseTree.TagsOf(loaded)];
            if (!names.SequenceEqual(Tags.Skip(1).Select(item => item.Value)))
            {
                string kept = tag;
                Tags.RemoveRange(1, Tags.Count - 1);
                Tags.AddRange(names.Select(name => new FilterChoice(name, "@" + name)));
                Tag = names.Contains(kept) ? kept : string.Empty;
            }

            Message = loaded.Count == 0 ? Strings.CasesNone : loaded.Any(project => project.List.IsPartial) ? Strings.CasesPartial : string.Empty;
        }

        Show();
    }

    public void Dispose()
    {
        documents.Changed -= RequestRefresh;
        runs.Changed -= OnRunChanged;
        refresh.Dispose();
    }

    private void RequestRefresh()
    {
        if (isVisible)
        {
            refresh.Request();
        }
    }

    private void OnRunChanged(RunInfo run)
    {
        Show();
        if (run.State == RunState.Finished)
        {
            RequestRefresh();
        }
    }

    private void ToggleGroup(string key)
    {
        lock (gate)
        {
            if (!closed.Remove(key))
            {
                closed.Add(key);
            }
        }

        Show();
    }

    private CaseRow? Find(string key)
    {
        lock (gate)
        {
            return Rows.FirstOrDefault(row => row.Key == key);
        }
    }

    private Task StartAsync(string key, bool isDebug, CancellationToken cancellationToken) => Find(key) is { Node.CaseIds.Count: > 0 } row
        ? runs.StartAsync(new RunRequest { ProjectFile = row.Node.ProjectFile, CaseIds = row.Node.CaseIds, IsDebug = isDebug }, cancellationToken)
        : Task.CompletedTask;

    private void Show()
    {
        lock (gate)
        {
            CaseTreeResult tree = CaseTree.Build(projects, Query, closed);
            Dictionary<string, RunState> states = new(StringComparer.OrdinalIgnoreCase);
            foreach (RunInfo run in runs.Open)
            {
                foreach (string id in run.CaseIds)
                {
                    states.TryAdd(run.ProjectFile + "|" + id, run.State);
                }
            }

            RowSync.Apply(Rows, tree.Nodes, row => row.Key, node => node.Key, node => new CaseRow(node, StateOf(node)), (row, node) => row.Update(node, StateOf(node)));
            string count = tree.Shown.Count == tree.Total
                ? UsageText.Format(Strings.CasesTotals, tree.Total)
                : UsageText.Format(Strings.CasesShown, tree.Shown.Count, tree.Total);
            string outcomes = UsageText.Outcomes(tree.Shown.Select(item => item.Item.Result?.Outcome));
            Totals = outcomes.Length == 0 ? count : $"{count}: {outcomes}";

            RunState? StateOf(CaseNode node) =>
                !node.IsGroup && states.TryGetValue(node.ProjectFile + "|" + node.CaseIds[0], out RunState state) ? state : null;
        }
    }
}
