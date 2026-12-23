using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Inspection;

/// <summary>One control of a snapshot.</summary>
/// <param name="Control">The facts.</param>
/// <param name="Parent">What contains it, or null for the main window.</param>
/// <param name="Patterns">What it can do.</param>
/// <param name="IsReadOnly">The user cannot type in it.</param>
/// <param name="IsDialog">It is a window that the main window owns.</param>
public sealed record ScreenNode(ScreenControl Control, string? Parent, IReadOnlyList<ControlPattern> Patterns, bool IsReadOnly, bool IsDialog);

/// <summary>
/// Searches a snapshot with the rules of the framework: the exact name or AutomationId, only visible controls, the outermost of nested
/// matches, and never more than one. The recorder uses it because a dialog can close right after a click.
/// </summary>
public sealed class ScreenIndex
{
    private readonly ImmutableArray<ScreenNode> nodes;
    private readonly Dictionary<string, ScreenNode> byId;
    private readonly Dictionary<string, ImmutableArray<ScreenNode>> parents = [];
    private readonly ILookup<string, ScreenNode> bySelector;

    public ScreenIndex(IEnumerable<ScreenNode> nodes)
    {
        this.nodes = [.. nodes.DistinctBy(node => node.Control.Id)];
        byId = this.nodes.ToDictionary(node => node.Control.Id);
        bySelector = this.nodes.Where(node => node.Parent is not null)
            .SelectMany(node => new[] { node.Control.Name, "#" + node.Control.AutomationId }.Distinct(), (node, selector) => (node, selector))
            .Where(pair => pair.selector is not ("" or "#"))
            .ToLookup(pair => pair.selector, pair => pair.node, StringComparer.Ordinal);
    }

    public IReadOnlyList<ScreenNode> Nodes => nodes;

    public ControlDetail? Read(string id)
    {
        if (!byId.TryGetValue(id, out ScreenNode? node))
        {
            return null;
        }

        ImmutableArray<ScreenNode> around = ParentsOf(node);
        ScreenNode? dialog = around.LastOrDefault(item => item.IsDialog);
        return new ControlDetail
        {
            Control = node.Control,
            Patterns = node.Patterns,
            IsReadOnly = node.IsReadOnly,
            Dialog = dialog?.Control,

            // The first node is the main window. It is no scope.
            Ancestors = [.. around.Skip(dialog is null ? 1 : around.IndexOf(dialog) + 1).Select(item => item.Control)],
        };
    }

    public SelectorResult Find(string selector, IReadOnlyList<ScreenScope> scopes)
    {
        ScreenNode? current = null;
        foreach (ScreenScope scope in scopes)
        {
            ScreenNode[] found = Search(scope.Selector, scope.IsDialog ? null : current, isDialog: scope.IsDialog);
            if (found.Length != 1)
            {
                return new SelectorResult(found.Length == 0 ? SelectorStatus.ScopeMissing : SelectorStatus.ScopeAmbiguous, [.. found.Select(node => node.Control)]);
            }

            current = found[0];
        }

        ScreenNode[] matches = Search(selector, current, isDialog: false);
        SelectorStatus status = matches.Length switch { 0 => SelectorStatus.Waiting, 1 => SelectorStatus.Found, _ => SelectorStatus.Ambiguous };
        return new SelectorResult(status, [.. matches.Select(node => node.Control)]);
    }

    private ScreenNode[] Search(string selector, ScreenNode? inside, bool isDialog)
    {
        ScreenNode[] found =
        [
            .. bySelector[selector].Where(node => !node.Control.IsOffscreen && (!isDialog || node.IsDialog) && (inside is null || ParentsOf(node).Contains(inside))),
        ];
        return [.. found.Where(node => !ParentsOf(node).Any(parent => found.Contains(parent)))];
    }

    /// <summary>From the main window to the direct parent. A node whose parent is unknown counts as a child of nothing.</summary>
    private ImmutableArray<ScreenNode> ParentsOf(ScreenNode node)
    {
        if (!parents.TryGetValue(node.Control.Id, out ImmutableArray<ScreenNode> known))
        {
            Stack<ScreenNode> found = [];
            for (ScreenNode? next = ParentOf(node); next is not null && next != node && !found.Contains(next); next = ParentOf(next))
            {
                found.Push(next);
            }

            parents[node.Control.Id] = known = [.. found];
        }

        return known;
    }

    private ScreenNode? ParentOf(ScreenNode node) => node.Parent is { } parent ? byId.GetValueOrDefault(parent) : null;
}
