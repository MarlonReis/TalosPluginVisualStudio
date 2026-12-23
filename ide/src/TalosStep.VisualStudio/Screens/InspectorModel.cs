using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Cases;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Screens;

/// <summary>One visible line of the tree.</summary>
internal sealed record ControlNode(ScreenControl Control, int Level, bool IsExpanded, bool IsGone, bool IsSelected);

/// <summary>One line of the tree. The same object stays while its control exists.</summary>
[DataContract]
internal sealed class ControlRow : NotifyPropertyChangedObject
{
    private string text = string.Empty;
    private string expander = string.Empty;
    private string margin = string.Empty;
    private bool isGone;
    private bool isSelected;

    public ControlRow(ControlNode node)
    {
        Id = node.Control.Id;
        Update(node);
    }

    [DataMember]
    public string Id { get; }

    [DataMember]
    public string Text
    {
        get => text;
        private set => SetProperty(ref text, value);
    }

    [DataMember]
    public string Expander
    {
        get => expander;
        private set => SetProperty(ref expander, value);
    }

    [DataMember]
    public string Margin
    {
        get => margin;
        private set => SetProperty(ref margin, value);
    }

    [DataMember]
    public bool IsGone
    {
        get => isGone;
        private set => SetProperty(ref isGone, value);
    }

    [DataMember]
    public bool IsSelected
    {
        get => isSelected;
        private set => SetProperty(ref isSelected, value);
    }

    public void Update(ControlNode node)
    {
        Text = ScreenTexts.Name(node.Control) + (node.IsGone ? $" ({Strings.ControlGone})" : string.Empty);
        Expander = !node.Control.HasChildren || node.IsGone ? string.Empty : node.IsExpanded ? "\u25BE" : "\u25B8";
        Margin = $"{node.Level * 16},0,0,0";
        IsGone = node.IsGone;
        IsSelected = node.IsSelected;
    }
}

/// <summary>One selector that finds only the chosen control.</summary>
[DataContract]
internal sealed class SuggestionRow(int index, SelectorSuggestion suggestion)
{
    public SelectorSuggestion Suggestion { get; } = suggestion;

    [DataMember]
    public string Key { get; } = $"{index}";

    [DataMember]
    public string Text { get; } = ScreenTexts.Selector(suggestion.Selector, suggestion.Scopes);

    [DataMember]
    public string Warning { get; } = ScreenTexts.Warnings(suggestion.Warnings);
}

/// <summary>The inspector window: the tree of one application, the details of a control and the test of a selector.</summary>
[DataContract]
internal sealed class InspectorModel : ScreenModel
{
    /// <summary>Separates the panels, from the outer one to the inner one.</summary>
    private const char PanelSeparator = '>';

    private readonly Dictionary<string, IReadOnlyList<ScreenControl>> children = [];
    private readonly HashSet<string> expanded = [];
    private CancellationTokenSource? picking;
    private ScreenControl? selected;
    private string details = string.Empty;
    private string noSelector = string.Empty;
    private string selector = string.Empty;
    private string panels = string.Empty;
    private string dialog = string.Empty;
    private string result = string.Empty;
    private string command = string.Empty;
    private bool isPicking;

    public InspectorModel(InspectorService service, IShell shell, LastCaret caret)
        : base(service, shell, caret)
    {
        RefreshTree = Create(RefreshAsync);
        Toggle = Create(ToggleAsync);
        Select = Create(SelectAsync);
        Pick = Create(PickAsync);
        StopPicking = new AsyncCommand((_, _) => CancelPickAsync());
        ShowPicture = Create(ShowPictureAsync);
        Use = Create(UseAsync);
        Test = Create(TestAsync);
        Insert = Create(InsertAsync);
    }

    [DataMember]
    public ObservableList<ControlRow> Rows { get; } = [];

    [DataMember]
    public ObservableList<SuggestionRow> Suggestions { get; } = [];

    /// <summary>The commands that the chosen control accepts.</summary>
    [DataMember]
    public ObservableList<FilterChoice> Commands { get; } = [];

    /// <summary>The controls that the selector finds.</summary>
    [DataMember]
    public ObservableList<FilterChoice> Matches { get; } = [];

    [DataMember]
    public string Details
    {
        get => details;
        private set => SetProperty(ref details, value);
    }

    /// <summary>Tells that the application needs an ID, when no selector is unique.</summary>
    [DataMember]
    public string NoSelector
    {
        get => noSelector;
        private set => SetProperty(ref noSelector, value);
    }

    [DataMember]
    public string Selector
    {
        get => selector;
        set => SetProperty(ref selector, value ?? string.Empty);
    }

    [DataMember]
    public string Panels
    {
        get => panels;
        set => SetProperty(ref panels, value ?? string.Empty);
    }

    [DataMember]
    public string Dialog
    {
        get => dialog;
        set => SetProperty(ref dialog, value ?? string.Empty);
    }

    [DataMember]
    public string Result
    {
        get => result;
        private set => SetProperty(ref result, value);
    }

    [DataMember]
    public string Command
    {
        get => command;
        set => SetProperty(ref command, value ?? string.Empty);
    }

    [DataMember]
    public bool IsPicking
    {
        get => isPicking;
        private set => SetProperty(ref isPicking, value);
    }

    [DataMember]
    public AsyncCommand RefreshTree { get; }

    [DataMember]
    public AsyncCommand Toggle { get; }

    [DataMember]
    public AsyncCommand Select { get; }

    [DataMember]
    public AsyncCommand Pick { get; }

    [DataMember]
    public AsyncCommand StopPicking { get; }

    [DataMember]
    public AsyncCommand ShowPicture { get; }

    [DataMember]
    public AsyncCommand Use { get; }

    [DataMember]
    public AsyncCommand Test { get; }

    [DataMember]
    public AsyncCommand Insert { get; }

    [DataMember]
    public string TreeText { get; } = Strings.InspectorTree;

    [DataMember]
    public string ReadText { get; } = Strings.InspectorRead;

    [DataMember]
    public string PickText { get; } = Strings.InspectorPick;

    [DataMember]
    public string PickingText { get; } = Strings.InspectorPicking;

    [DataMember]
    public string CancelText { get; } = Strings.CancelAction;

    [DataMember]
    public string PictureText { get; } = Strings.InspectorPicture;

    [DataMember]
    public string ExpandText { get; } = Strings.CasesExpand;

    [DataMember]
    public string SuggestionsText { get; } = Strings.InspectorSuggestions;

    [DataMember]
    public string UseText { get; } = Strings.InspectorUse;

    [DataMember]
    public string SelectorText { get; } = Strings.InspectorSelector;

    [DataMember]
    public string PanelsText { get; } = Strings.InspectorPanels;

    [DataMember]
    public string DialogText { get; } = Strings.InspectorDialog;

    [DataMember]
    public string TestText { get; } = Strings.InspectorTest;

    [DataMember]
    public string CommandText { get; } = Strings.InspectorCommand;

    [DataMember]
    public string InsertText { get; } = Strings.InspectorInsert;

    /// <inheritdoc/>
    protected override void OnWindowChanged()
    {
        children.Clear();
        expanded.Clear();
        selected = null;
        Rows.Clear();
        Forget();
        Message = SelectedWindow.Length == 0 ? Strings.ScreenChoose : string.Empty;
    }

    private void Forget()
    {
        Suggestions.Clear();
        Commands.Clear();
        Matches.Clear();
        (Details, NoSelector, Result) = (string.Empty, string.Empty, string.Empty);
    }

    /// <summary>Reads again every open level. The chosen control stays, marked when the application removed it.</summary>
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (Window() is not { } window)
        {
            return;
        }

        children.Clear();
        await LoadAsync(window, null, cancellationToken).ConfigureAwait(false);
        Queue<ScreenControl> open = new(children[string.Empty].Where(control => expanded.Contains(control.Id)));
        while (open.TryDequeue(out ScreenControl? parent))
        {
            await LoadAsync(window, parent.Id, cancellationToken).ConfigureAwait(false);
            foreach (ScreenControl child in children[parent.Id].Where(control => expanded.Contains(control.Id)))
            {
                open.Enqueue(child);
            }
        }

        Show();
    }

    private async Task LoadAsync(string window, string? parent, CancellationToken cancellationToken)
    {
        ScreenChildrenResult found = await Service.InvokeAsync<ScreenChildrenResult>(
            ProtocolInfo.ScreenChildrenMethod, new ScreenChildrenRequest(window, parent), cancellationToken).ConfigureAwait(false);
        children[parent ?? string.Empty] = found.Controls;
        Message = found.IsGone ? Strings.ControlRemoved : found.IsPartial ? Strings.InspectorPartial : Message;
    }

    private async Task ToggleAsync(string id, CancellationToken cancellationToken)
    {
        if (Window() is not { } window)
        {
            return;
        }

        if (!expanded.Remove(id))
        {
            await LoadAsync(window, id, cancellationToken).ConfigureAwait(false);
            expanded.Add(id);
        }

        Show();
    }

    private async Task SelectAsync(string id, CancellationToken cancellationToken)
    {
        if (Window() is not { } window)
        {
            return;
        }

        InspectionResult found = await Service.InvokeAsync<InspectionResult>(
            ProtocolInfo.InspectMethod, new ScreenControlRequest(window, id) { Masks = Masks }, cancellationToken).ConfigureAwait(false);
        Forget();
        if (found.Detail is not { } detail)
        {
            Message = Strings.ControlRemoved;
            return;
        }

        selected = detail.Control;
        await HighlightAsync(window, [id], cancellationToken).ConfigureAwait(false);
        Details = ScreenTexts.Details(detail);
        Suggestions.AddRange(found.Suggestions.Select((item, index) => new SuggestionRow(index, item)));
        Commands.AddRange(found.Commands.Select(name => new FilterChoice(name, name)));
        Command = found.Commands.Count > 0 ? found.Commands[0] : string.Empty;
        NoSelector = found.Suggestions.Count == 0 ? UsageText.Format(Strings.InspectorNoSelector, ScreenTexts.Name(detail.Control)) : string.Empty;
        if (Suggestions.Count > 0)
        {
            Fill(Suggestions[0].Suggestion);
        }

        // A control that was picked on the screen can be in a closed part of the tree.
        foreach (string? parent in detail.Ancestors.Select(item => (string?)item.Id).Prepend(null))
        {
            if (!children.ContainsKey(parent ?? string.Empty))
            {
                await LoadAsync(window, parent, cancellationToken).ConfigureAwait(false);
            }

            if (parent is not null)
            {
                expanded.Add(parent);
            }
        }

        Show();
    }

    private Task HighlightAsync(string window, IReadOnlyList<string> controls, CancellationToken cancellationToken) =>
        Service.InvokeAsync<bool>(ProtocolInfo.HighlightMethod, new HighlightRequest(window, controls), cancellationToken);

    private async Task PickAsync(CancellationToken cancellationToken)
    {
        if (Window() is not { } window)
        {
            return;
        }

        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        (picking, IsPicking) = (source, true);
        string? control;
        try
        {
            control = (await Service.InvokeAsync<PickResult>(ProtocolInfo.PickMethod, new ScreenWindowRequest(window), source.Token).ConfigureAwait(false)).Control;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            control = null;
        }
        finally
        {
            (picking, IsPicking) = (null, false);
        }

        if (control is not null)
        {
            await SelectAsync(control, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task CancelPickAsync() => picking?.CancelAsync() ?? Task.CompletedTask;

    private async Task ShowPictureAsync(CancellationToken cancellationToken)
    {
        if (Window() is not { } window)
        {
            return;
        }

        PictureResult picture = await Service.InvokeAsync<PictureResult>(
            ProtocolInfo.PictureMethod, new PictureRequest(window, selected?.Id, Masks), cancellationToken).ConfigureAwait(false);
        if (picture.Png is null)
        {
            Message = Strings.InspectorNoPicture;
            return;
        }

        string title = Known.First(item => item.Id == window).Title;
        await Shell.ShowPictureAsync(title, selected is null ? Strings.PictureHidden : $"{ScreenTexts.Name(selected)}. {Strings.PictureHidden}", picture.Png, cancellationToken)
            .ConfigureAwait(false);
    }

    private Task UseAsync(string key, CancellationToken cancellationToken)
    {
        if (Suggestions.FirstOrDefault(row => row.Key == key) is not { } row)
        {
            return Task.CompletedTask;
        }

        Fill(row.Suggestion);
        return TestAsync(cancellationToken);
    }

    private void Fill(SelectorSuggestion suggestion)
    {
        Selector = suggestion.Selector;
        Dialog = DialogOf(suggestion);
        Panels = PanelsOf(suggestion);
    }

    /// <summary>The scopes in the text boxes. A suggestion keeps its own, because a name can have the separator in it.</summary>
    private IReadOnlyList<ScreenScope> Scopes()
    {
        SelectorSuggestion? same = Suggestions.Select(row => row.Suggestion).FirstOrDefault(item =>
            (Selector, Dialog, Panels) == (item.Selector, DialogOf(item), PanelsOf(item)));
        return same?.Scopes ??
        [
            .. Dialog.Length == 0 ? Array.Empty<ScreenScope>() : [new ScreenScope(Dialog, true)],
            .. Panels.Split(PanelSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(panel => new ScreenScope(panel, false)),
        ];
    }

    private async Task TestAsync(CancellationToken cancellationToken)
    {
        if (Window() is not { } window)
        {
            return;
        }

        SelectorResult found = await Service.InvokeAsync<SelectorResult>(
            ProtocolInfo.TestSelectorMethod, new SelectorRequest(window, Selector, Scopes()) { Masks = Masks }, cancellationToken).ConfigureAwait(false);
        await HighlightAsync(window, [.. found.Matches.Select(match => match.Id)], cancellationToken).ConfigureAwait(false);
        Matches.Clear();
        Matches.AddRange(found.Matches.Select(match => new FilterChoice(match.Id, ScreenTexts.Name(match))));
        Result = $"{ScreenTexts.Result(found)} {ScreenTexts.Warnings(found.Warnings)}".TrimEnd();
    }

    private async Task InsertAsync(CancellationToken cancellationToken)
    {
        if (!Enum.TryParse(Command, out TestCommand chosen) || string.IsNullOrWhiteSpace(Selector))
        {
            Message = Strings.InspectorChooseCommand;
            return;
        }

        if (Place(".cs", Strings.InspectorNoCursor) is not { } place)
        {
            return;
        }

        RecordedStep step = new() { Command = chosen, Selector = Selector, Scopes = Scopes() };
        await ApplyAsync(
            await Service.InvokeHostAsync<EditResult>(
                ProtocolInfo.InsertCommandMethod, new InsertCommandRequest(place.Path, place.Line, place.Column, step), cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
    }

    private void Show()
    {
        List<ControlNode> nodes = [];
        Add(string.Empty, 0);
        if (selected is { } control && nodes.All(node => node.Control.Id != control.Id) && Rows.FirstOrDefault(row => row.Id == control.Id) is { } old
            && !IsHidden(control.Id))
        {
            int index = Math.Min(Rows.IndexOf(old), nodes.Count);
            nodes.Insert(index, new ControlNode(control, index == 0 ? 0 : nodes[index - 1].Level, IsExpanded: false, IsGone: true, IsSelected: true));
        }

        RowSync.Apply(Rows, nodes, row => row.Id, node => node.Control.Id, node => new ControlRow(node), (row, node) => row.Update(node));

        void Add(string parent, int level)
        {
            foreach (ScreenControl item in children.GetValueOrDefault(parent, []).DistinctBy(item => item.Id))
            {
                bool isExpanded = expanded.Contains(item.Id);
                nodes.Add(new ControlNode(item, level, isExpanded, IsGone: false, item.Id == selected?.Id));
                if (isExpanded)
                {
                    Add(item.Id, level + 1);
                }
            }
        }
    }

    /// <summary>A control in a level that the user closed still exists.</summary>
    private bool IsHidden(string id) => children.Values.Any(level => level.Any(item => item.Id == id));

    private static string DialogOf(SelectorSuggestion item) => item.Scopes.FirstOrDefault(scope => scope.IsDialog)?.Selector ?? string.Empty;

    private static string PanelsOf(SelectorSuggestion item) =>
        string.Join($" {PanelSeparator} ", item.Scopes.Where(scope => !scope.IsDialog).Select(scope => scope.Selector));
}
