using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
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
    private OutlineForm? notice;
    private System.Windows.Forms.Timer? timer;
    private int isLearning;
    private int isDisposed;

    /// <summary>Runs on the thread of the worker.</summary>
    public void Start()
    {
        recorder.Learn(TakeSnapshot());
        Automation.AddAutomationEventHandler(InvokePattern.InvokedEvent, root, TreeScope.Subtree, OnInvoked);
        Automation.AddAutomationEventHandler(SelectionItemPattern.ElementSelectedEvent, root, TreeScope.Subtree, OnSelected);
        Automation.AddAutomationEventHandler(WindowPattern.WindowOpenedEvent, root, TreeScope.Subtree, OnOpened);
        Automation.AddAutomationPropertyChangedEventHandler(
            root,
            TreeScope.Subtree,
            OnChanged,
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
            timer?.Dispose();
            notice?.Dispose();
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
        }
        else if (!Desktop.IsIconic(window) && NativeMethods.GetWindowRect(window, out NativeMethods.Bounds bounds))
        {
            notice!.Surround(Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
        }
        else
        {
            notice!.Hide();
        }
    }

    /// <summary>One request reads the whole tree, with the dialogs, because UI Automation keeps them under their owner.</summary>
    private ScreenIndex TakeSnapshot()
    {
        List<ScreenNode> nodes = [];
        Queue<(AutomationElement Element, string? Parent)> open = new([(root.GetUpdatedCache(ElementReader.Request(TreeScope.Subtree)), null)]);
        while (nodes.Count < MostControls && open.TryDequeue(out (AutomationElement Element, string? Parent) next))
        {
            AutomationElementCollection children = next.Element.CachedChildren;
            ScreenControl control = ElementReader.Describe(next.Element, children.Count > 0);
            nint own = next.Element.Cached.NativeWindowHandle;
            nodes.Add(new ScreenNode(
                control,
                next.Parent,
                ElementReader.PatternsOf(next.Element),
                ElementReader.IsReadOnly(next.Element),
                own != 0 && own != window && Desktop.GetWindow(own, NativeMethods.OwnerRelation) == window));
            foreach (AutomationElement child in children)
            {
                open.Enqueue((child, control.Id));
            }
        }

        return new ScreenIndex(nodes);
    }

    private void OnInvoked(object sender, AutomationEventArgs e) => Handle(sender, element => Report(TestCommand.Click, element, element, null));

    private void OnSelected(object sender, AutomationEventArgs e) => Handle(sender, item =>
    {
        SelectionItemPattern pattern = (SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern);
        AutomationElement container = pattern.Current.SelectionContainer ?? TreeWalker.ControlViewWalker.GetParent(item);
        Report(TestCommand.Select, container, item, item.Current.Name);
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
        else if (element.Current is { ControlType: var type } facts && (type == ControlType.Edit || type == ControlType.Document))
        {
            // The new value of a password field is not even read from the event.
            Report(TestCommand.Fill, element, element, facts.IsPassword ? null : e.NewValue as string);
        }
    });

    private void OnOpened(object sender, AutomationEventArgs e) => Handle(sender, _ => recorder.Learn(TakeSnapshot()));

    private void OnStructureChanged(object sender, StructureChangedEventArgs e)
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
        try
        {
            await worker.InvokeAsync(
                () =>
                {
                    recorder.Learn(TakeSnapshot());
                    return true;
                },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            // The window changed again or closed. Another event follows, or the recording ends.
        }
    }

    private void Report(TestCommand command, AutomationElement target, AutomationElement touched, string? argument)
    {
        TimeSpan sinceInput = NativeMethods.SinceInput();
        bool isTouched = IsTouched(touched) || (target != touched && IsTouched(target));
        string id = ElementReader.IdOf(target);
        if (!recorder.Knows(id))
        {
            recorder.Learn(TakeSnapshot());
        }

        recorder.Add(new ScreenEvent(command, id, argument, sinceInput, isTouched));
    }

    /// <summary>The user acts on the control that has the focus or that is under the pointer.</summary>
    private static bool IsTouched(AutomationElement element)
    {
        if (element.Current.HasKeyboardFocus)
        {
            return true;
        }

        return NativeMethods.GetCursorPos(out NativeMethods.Position position) && ElementReader.AreaOf(element).Contains(position.X, position.Y);
    }

    private static bool IsExpected(Exception exception) =>
        exception is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException;

    /// <summary>An exception in a handler would end the process, and with it the recording.</summary>
    private static void Handle(object sender, Action<AutomationElement> action)
    {
        try
        {
            action((AutomationElement)sender);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            // The control closed before it could be read.
        }
    }
}
