using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using TalosStep.Ide.Engine.Inspection;
using TalosStep.Ide.Engine.Recorder;
using TalosStep.Ide.Host.Inspection;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Inspector;

/// <summary>
/// Listens to one window and its dialogs, and shows a frame around the window all the time. It registers for events and reads facts. It
/// calls no pattern that changes a control.
/// </summary>
internal sealed class RecordingWatch(nint window, ScreenRecorder recorder, IScreenWorker worker, OverlayThread overlay) : IDisposable
{
    private const int MostControls = 5000;
    private const int NoticeInterval = 200;
    private const int LearnDelay = 200;

    private readonly AutomationElement root = AutomationElement.FromHandle(window);
    private readonly ClickFilter clicks = new();
    private OutlineForm? notice;
    private System.Windows.Forms.Timer? timer;
    private int isLearning;
    private nint[] dialogs = [];

    /// <summary>The buttons of the last snapshot.</summary>
    private volatile Clickable[] buttons = [];

    // Where each control was in the last snapshot. A click can close its dialog, and then the event has no place any more.
    private readonly ConcurrentDictionary<string, Rectangle> places = [];
    private int isDisposed;

    /// <summary>Runs on the thread of the worker.</summary>
    public void Start()
    {
        recorder.Learn(TakeSnapshot());
        using IDisposable facts = ElementReader.EventRequest().Activate();
        Automation.AddAutomationEventHandler(InvokePattern.InvokedEvent, root, TreeScope.Subtree, OnInvoked);
        Automation.AddAutomationEventHandler(SelectionItemPattern.ElementSelectedEvent, root, TreeScope.Subtree, OnSelected);
        Automation.AddAutomationEventHandler(WindowPattern.WindowOpenedEvent, root, TreeScope.Subtree, OnOpened);
        Automation.AddAutomationPropertyChangedEventHandler(
            root,
            TreeScope.Subtree,
            OnChanged,
            AutomationElement.NameProperty,
            ValuePattern.ValueProperty,
            TogglePattern.ToggleStateProperty,
            ScrollPattern.VerticalScrollPercentProperty);
        Automation.AddStructureChangedEventHandler(root, TreeScope.Subtree, OnStructureChanged);
        overlay.Post(ShowNotice);
    }

    /// <summary>Windows can wait for the application here, so the caller does not wait.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref isDisposed, 1) != 0)
        {
            return;
        }

        recorder.Stop();
        overlay.Post(() =>
        {
            timer!.Dispose();
            notice!.Dispose();
        });
        _ = Task.Run(() =>
        {
            Automation.RemoveAutomationEventHandler(InvokePattern.InvokedEvent, root, OnInvoked);
            Automation.RemoveAutomationEventHandler(SelectionItemPattern.ElementSelectedEvent, root, OnSelected);
            Automation.RemoveAutomationEventHandler(WindowPattern.WindowOpenedEvent, root, OnOpened);
            Automation.RemoveAutomationPropertyChangedEventHandler(root, OnChanged);
            Automation.RemoveStructureChangedEventHandler(root, OnStructureChanged);
        });
    }

    private void ShowNotice()
    {
        notice = new OutlineForm(Color.Crimson, "TalosStep: REC");
        timer = new System.Windows.Forms.Timer { Interval = NoticeInterval };
        timer.Tick += (_, _) => FollowWindow();
        timer.Start();
        FollowWindow();
    }

    private void FollowWindow()
    {
        if (!Desktop.IsWindow(window))
        {
            // The recording ends with the application. What was recorded stays.
            Dispose();
            return;
        }

        NativeMethods.GetWindowRect(window, out NativeMethods.Bounds bounds);
        notice!.Surround(Desktop.IsIconic(window) ? Rectangle.Empty : bounds.ToRectangle());

        // Windows reports a new dialog to its own parent, which is the desktop and not this window.
        nint[] now = ReadDialogs();
        if (!now.SequenceEqual(dialogs))
        {
            dialogs = now;
            LearnSoon();
        }
    }

    private nint[] ReadDialogs()
    {
        List<nint> found = [];
        NativeMethods.EnumWindows(
            (other, _) =>
            {
                if (Desktop.GetWindow(other, NativeMethods.OwnerRelation) == window && Desktop.IsWindowVisible(other))
                {
                    found.Add(other);
                }

                return true;
            },
            0);
        return [.. found.Order()];
    }

    /// <summary>One request reads the whole tree, with the dialogs, because UI Automation keeps them under their owner.</summary>
    private ScreenIndex TakeSnapshot()
    {
        List<ScreenNode> nodes = [];
        List<Clickable> clickable = [];
        Queue<(AutomationElement Element, string? Parent, bool IsInDialog)> open = new([(root.GetUpdatedCache(ElementReader.Request(TreeScope.Subtree)), null, false)]);
        while (nodes.Count < MostControls && open.TryDequeue(out (AutomationElement Element, string? Parent, bool IsInDialog) next))
        {
            AutomationElementCollection children = next.Element.CachedChildren;
            ScreenControl control = ElementReader.Describe(next.Element, children.Count > 0);
            Rectangle area = places[control.Id] = ElementReader.AreaOf(next.Element.Cached.BoundingRectangle);
            ControlPattern[] patterns = ElementReader.PatternsOf(next.Element);
            nint own = next.Element.Cached.NativeWindowHandle;
            bool isDialog = own != 0 && own != window && Desktop.GetWindow(own, NativeMethods.OwnerRelation) == window;
            if (patterns.Contains(ControlPattern.Invoke))
            {
                clickable.Add(new Clickable(control.Id, area, next.IsInDialog));
            }

            nodes.Add(new ScreenNode(
                control,
                next.Parent,
                patterns,
                ElementReader.IsReadOnly(next.Element),
                isDialog));
            foreach (AutomationElement child in children)
            {
                open.Enqueue((child, control.Id, next.IsInDialog || isDialog));
            }
        }

        buttons = [.. clickable];
        return new ScreenIndex(nodes);
    }

    internal void OnInvoked(object? sender, AutomationEventArgs e)
    {
        if (sender is null)
        {
            ReportLostClick();
            return;
        }

        Handle(sender, element => ReportClick(element, isInvoked: true));
    }

    private void OnSelected(object sender, AutomationEventArgs e) => Handle(sender, item =>
    {
        AutomationElement container = item.GetCachedPropertyValue(SelectionItemPattern.SelectionContainerProperty) as AutomationElement
            ?? TreeWalker.ControlViewWalker.GetParent(item);
        Report(TestCommand.Select, container, item, item.Cached.Name);
    });

    private void OnChanged(object sender, AutomationPropertyChangedEventArgs e) => Handle(sender, element =>
    {
        if (e.Property == TogglePattern.ToggleStateProperty)
        {
            if ((ToggleState)Convert.ToInt32(e.NewValue, CultureInfo.InvariantCulture) is (ToggleState.On or ToggleState.Off) and var state)
            {
                Report(TestCommand.SetChecked, element, element, state == ToggleState.On ? "true" : "false");
            }
        }
        else if (e.Property == ScrollPattern.VerticalScrollPercentProperty)
        {
            Report(TestCommand.Scroll, element, element, RecordingBuilder.PercentOf(Convert.ToDouble(e.NewValue, CultureInfo.InvariantCulture)));
        }
        else if (e.Property == AutomationElement.NameProperty)
        {
            if (element.Cached.ControlType == ControlType.Button)
            {
                ReportClick(element, isInvoked: false);
            }
        }
        else if (element.Cached is { ControlType: var type } facts && (type == ControlType.Edit || type == ControlType.Document))
        {
            // The new value of a password field is not even read from the event.
            Report(TestCommand.Fill, element, element, facts.IsPassword ? null : e.NewValue as string);
        }
    });

    private void OnOpened(object sender, AutomationEventArgs e) => LearnSoon();

    private void OnStructureChanged(object sender, StructureChangedEventArgs e) => LearnSoon();

    /// <summary>The thread of the events does not wait for the snapshot, because a late event looks like the work of the application.</summary>
    private void LearnSoon()
    {
        if (Interlocked.Exchange(ref isLearning, 1) == 0)
        {
            _ = LearnAsync();
        }
    }

    /// <summary>A page that changes sends many events, so they share one snapshot.</summary>
    private async Task LearnAsync()
    {
        await Task.Delay(LearnDelay).ConfigureAwait(false);
        Volatile.Write(ref isLearning, 0);

        // Without an answer, the window changed again or closed. Another event follows, or the recording ends.
        await worker.InvokeAsync(() => Answers.OrGone(Learn, false), CancellationToken.None).ConfigureAwait(false);
    }

    private bool Learn()
    {
        recorder.Learn(TakeSnapshot());
        return true;
    }

    /// <summary>
    /// The button closed its dialog, and Windows does not say any more which one it was. The person clicked it, so it was under the pointer.
    /// </summary>
    private void ReportLostClick()
    {
        NativeMethods.Position position = NativeMethods.Pointer();
        if (ButtonAt(buttons, position.X, position.Y) is { } id && clicks.IsNew(id, isInvoked: true, TimeSpan.FromMilliseconds(Environment.TickCount64)))
        {
            recorder.Add(new ScreenEvent(TestCommand.Click, id, null, NativeMethods.SinceInput(), IsTouched: true));
        }
    }

    /// <summary>A dialog covers its window, and a small button can be inside a large one.</summary>
    internal static string? ButtonAt(IEnumerable<Clickable> buttons, int x, int y) => buttons
        .Where(button => button.Area.Contains(x, y))
        .OrderByDescending(button => button.IsInDialog)
        .ThenBy(button => button.Area.Width * button.Area.Height)
        .FirstOrDefault()?.Id;

    private void ReportClick(AutomationElement button, bool isInvoked)
    {
        if (clicks.IsNew(ElementReader.CachedIdOf(button), isInvoked, TimeSpan.FromMilliseconds(Environment.TickCount64)))
        {
            Report(TestCommand.Click, button, button, null);
        }
    }

    /// <param name="command">The command that repeats what happened.</param>
    /// <param name="target">The control of the command. It is not <paramref name="touched"/> for an item of a list.</param>
    /// <param name="touched">The control of the event, with the facts of that moment.</param>
    /// <param name="argument">The text, the item, the state or the percentage.</param>
    private void Report(TestCommand command, AutomationElement target, AutomationElement touched, string? argument)
    {
        TimeSpan sinceInput = NativeMethods.SinceInput();
        string id = target == touched ? ElementReader.CachedIdOf(target) : ElementReader.IdOf(target);
        bool isTouched = IsTouched(touched.Cached) || IsUnderPointer(places.GetValueOrDefault(ElementReader.CachedIdOf(touched)))
            || (target != touched && IsTouched(target.Current));
        if (!recorder.Knows(id))
        {
            Learn();
        }

        recorder.Add(new ScreenEvent(command, id, argument, sinceInput, isTouched));
    }

    /// <summary>The user acts on the control that has the focus or that is under the pointer.</summary>
    private static bool IsTouched(AutomationElement.AutomationElementInformation facts) =>
        facts.HasKeyboardFocus || IsUnderPointer(ElementReader.AreaOf(facts.BoundingRectangle));

    private static bool IsUnderPointer(Rectangle area)
    {
        NativeMethods.Position position = NativeMethods.Pointer();
        return area.Contains(position.X, position.Y);
    }

    /// <summary>A button and where it was.</summary>
    internal sealed record Clickable(string Id, Rectangle Area, bool IsInDialog);

    /// <summary>
    /// An exception in a handler would end the process, and with it the recording. Windows names no control when it closed before the event.
    /// </summary>
    internal static void Handle(object? sender, Action<AutomationElement> action) => Answers.OrGone(
        () =>
        {
            action(sender as AutomationElement ?? throw new ElementNotAvailableException());
            return true;
        },
        false);
}
