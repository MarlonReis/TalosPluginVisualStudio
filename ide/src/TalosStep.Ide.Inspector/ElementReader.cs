using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Automation;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Inspector;

/// <summary>Reads facts about controls. It never reads the value of a field.</summary>
internal static class ElementReader
{
    private const int MostText = 200;

    private static readonly TimeSpan _insideTime = TimeSpan.FromSeconds(2);

    private static readonly (AutomationProperty Property, ControlPattern Pattern)[] _patterns =
    [
        (AutomationElement.IsInvokePatternAvailableProperty, ControlPattern.Invoke),
        (AutomationElement.IsValuePatternAvailableProperty, ControlPattern.Value),
        (AutomationElement.IsSelectionPatternAvailableProperty, ControlPattern.Selection),
        (AutomationElement.IsSelectionItemPatternAvailableProperty, ControlPattern.SelectionItem),
        (AutomationElement.IsTogglePatternAvailableProperty, ControlPattern.Toggle),
        (AutomationElement.IsScrollPatternAvailableProperty, ControlPattern.Scroll),
        (AutomationElement.IsExpandCollapsePatternAvailableProperty, ControlPattern.ExpandCollapse),
        (AutomationElement.IsTextPatternAvailableProperty, ControlPattern.Text),
    ];

    private static readonly AutomationProperty[] _clicked =
    [
        AutomationElement.IsInvokePatternAvailableProperty, AutomationElement.IsTogglePatternAvailableProperty,
        AutomationElement.IsSelectionItemPatternAvailableProperty,
    ];

    /// <summary>One request for all facts of a control. Without it, every fact is a call to the other process.</summary>
    public static CacheRequest Request(TreeScope scope)
    {
        CacheRequest request = new() { TreeScope = scope, TreeFilter = Automation.ControlViewCondition };
        AutomationProperty[] properties =
        [
            AutomationElement.RuntimeIdProperty, AutomationElement.NameProperty, AutomationElement.AutomationIdProperty,
            AutomationElement.ControlTypeProperty, AutomationElement.IsEnabledProperty, AutomationElement.IsOffscreenProperty,
            AutomationElement.IsPasswordProperty, AutomationElement.NativeWindowHandleProperty, AutomationElement.ProcessIdProperty,
            AutomationElement.BoundingRectangleProperty, ValuePattern.IsReadOnlyProperty, .. _patterns.Select(item => item.Property),
        ];
        foreach (AutomationProperty property in properties)
        {
            request.Add(property);
        }

        return request;
    }

    /// <summary>
    /// The facts that come together with an event. A click can close its dialog, so nobody can ask the button about them later.
    /// </summary>
    public static CacheRequest EventRequest()
    {
        CacheRequest request = Request(TreeScope.Element);
        request.Add(AutomationElement.HasKeyboardFocusProperty);
        request.Add(SelectionItemPattern.SelectionContainerProperty);
        return request;
    }

    public static string IdOf(AutomationElement element) => string.Join('.', element.GetRuntimeId());

    public static string CachedIdOf(AutomationElement element) =>
        string.Join('.', (int[])element.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty));

    /// <summary>The element needs the facts of <see cref="Request"/>.</summary>
    public static ScreenControl Describe(AutomationElement element, bool hasChildren)
    {
        AutomationElement.AutomationElementInformation facts = element.Cached;
        return new ScreenControl
        {
            Id = CachedIdOf(element),
            Name = Shorten(facts.Name),
            AutomationId = Shorten(facts.AutomationId),
            Type = facts.ControlType.ProgrammaticName.Replace("ControlType.", string.Empty, StringComparison.Ordinal),
            IsEnabled = facts.IsEnabled,
            IsOffscreen = facts.IsOffscreen,
            IsPassword = facts.IsPassword,
            HasChildren = hasChildren,
        };
    }

    public static ControlPattern[] PatternsOf(AutomationElement element) =>
        [.. _patterns.Where(item => element.GetCachedPropertyValue(item.Property) is true).Select(item => item.Pattern)];

    public static bool IsReadOnly(AutomationElement element) => (bool)element.GetCachedPropertyValue(ValuePattern.IsReadOnlyProperty);

    /// <summary>Returns an empty area for a control that is not on the screen.</summary>
    public static Rectangle AreaOf(System.Windows.Rect area) => area.IsEmpty
        ? Rectangle.Empty
        : Rectangle.FromLTRB((int)Math.Floor(area.Left), (int)Math.Floor(area.Top), (int)Math.Ceiling(area.Right), (int)Math.Ceiling(area.Bottom));

    /// <summary>
    /// The control at a place of the screen. Some applications answer with a panel, although a control inside it is at that place, so this
    /// also looks inside.
    /// </summary>
    public static AutomationElement ControlAt(int x, int y)
    {
        System.Windows.Point place = new(x, y);
        return ControlOf(InsideOf(AutomationElement.FromPoint(place), place));
    }

    /// <summary>The control at the place inside a panel, or the element itself.</summary>
    internal static AutomationElement InsideOf(AutomationElement found, System.Windows.Point place)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (found.Current.ControlType == ControlType.Pane && watch.Elapsed < _insideTime && ChildAt(found, place, watch) is { } child)
        {
            found = child;
        }

        return found;
    }

    /// <summary>The smallest visible child at the place. Only a panel can hide a control, so lists and tables are not searched.</summary>
    private static AutomationElement? ChildAt(AutomationElement panel, System.Windows.Point place, Stopwatch watch)
    {
        CacheRequest request = Request(TreeScope.Element);
        TreeWalker walker = TreeWalker.ControlViewWalker;
        AutomationElement? best = null;
        double least = double.MaxValue;
        for (AutomationElement? child = walker.GetFirstChild(panel, request); child is not null && watch.Elapsed < _insideTime; child = walker.GetNextSibling(child, request))
        {
            System.Windows.Rect area = child.Cached.BoundingRectangle;
            if (!child.Cached.IsOffscreen && area.Contains(place) && area.Width * area.Height < least)
            {
                (best, least) = (child, area.Width * area.Height);
            }
        }

        return best;
    }

    /// <summary>The text inside a button is an element too, but a click on it goes to the button.</summary>
    public static AutomationElement ControlOf(AutomationElement element) =>
        element.Current.ControlType == ControlType.Text && IsClicked(TreeWalker.ControlViewWalker.GetParent(element))
            ? TreeWalker.ControlViewWalker.GetParent(element)
            : element;

    private static bool IsClicked(AutomationElement element) => _clicked.Any(property => (bool)element.GetCurrentPropertyValue(property));

    /// <summary>What contains the control, from the direct parent to the window.</summary>
    public static IEnumerable<AutomationElement> ParentsOf(AutomationElement element, CacheRequest request)
    {
        TreeWalker walker = TreeWalker.ControlViewWalker;
        for (AutomationElement? parent = walker.GetParent(element, request); parent is not null; parent = walker.GetParent(parent, request))
        {
            yield return parent;
        }
    }

    /// <summary>The name of a text control can be a whole document.</summary>
    internal static string Shorten(string? text) => text is null ? string.Empty : text.Length <= MostText ? text : text[..MostText];
}
