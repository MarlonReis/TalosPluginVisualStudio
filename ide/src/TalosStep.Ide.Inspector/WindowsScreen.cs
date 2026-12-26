using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using TalosStep.Core;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Engine.Recorder;
using TalosStep.Ide.Host.Inspection;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Inspector;

/// <summary>The real screen. Searches and pictures use the code of the framework.</summary>
/// <param name="worker">The thread of UI Automation.</param>
/// <param name="overlay">Draws the marks.</param>
/// <param name="mostKnown">How many controls to remember. After that it starts again.</param>
internal sealed class WindowsScreen(IScreenWorker worker, OverlayThread overlay, int mostKnown = 20_000) : IScreen
{
    private const int MostItems = 500;

    private static readonly TimeSpan _levelTime = TimeSpan.FromSeconds(3);

    // Only the thread of the worker uses it.
    private readonly Dictionary<string, AutomationElement> known = [];

    public IReadOnlyList<ScreenWindow> ListWindows()
    {
        List<ScreenWindow> found = [];
        bool isElevated = NativeMethods.IsElevated(Environment.ProcessId) == true;
        char[] text = new char[512];
        NativeMethods.EnumWindows(
            (window, _) =>
            {
                int length = NativeMethods.GetWindowText(window, text, text.Length);
                Desktop.GetWindowThreadProcessId(window, out int process);
                if (length > 0 && process != Environment.ProcessId && IsShown(window) && Desktop.InCurrentSession(process))
                {
                    found.Add(new ScreenWindow(
                        window.ToString("X", CultureInfo.InvariantCulture), new string(text, 0, length), NameOf(process), process, CanRead(isElevated, NativeMethods.IsElevated(process))));
                }

                return true;
            },
            0);
        return [.. found.OrderBy(window => window.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    public ScreenChildrenResult ListChildren(string window, string? parent)
    {
        nint handle = Open(window);
        CacheRequest request = ElementReader.Request(TreeScope.Element);
        if (parent is null)
        {
            AutomationElement root = AutomationElement.FromHandle(handle).GetUpdatedCache(request);
            return new ScreenChildrenResult([Remember(root)], false, false);
        }

        ScreenChildrenResult gone = new([], true, false);
        return Ask(
            handle,
            parent,
            element =>
            {
                Stopwatch watch = Stopwatch.StartNew();
                List<ScreenControl> controls = [];
                TreeWalker walker = TreeWalker.ControlViewWalker;
                AutomationElement? child = walker.GetFirstChild(element, request);
                for (; child is not null && controls.Count < MostItems && watch.Elapsed < _levelTime; child = walker.GetNextSibling(child, request))
                {
                    controls.Add(Remember(child));
                }

                return new ScreenChildrenResult(controls, false, child is not null);
            },
            gone);
    }

    public ControlDetail? Read(string window, string control)
    {
        nint handle = Open(window);
        return Ask(handle, control, element => Read(handle, element), null);
    }

    public SelectorResult Find(string window, string selector, IReadOnlyList<ScreenScope> scopes) =>
        Answers.OrAmbiguous(() => FindIn(window, selector, scopes), new SelectorResult(SelectorStatus.ScopeAmbiguous, []));

    private SelectorResult FindIn(string window, string selector, IReadOnlyList<ScreenScope> scopes)
    {
        nint handle = Open(window);
        Desktop.GetWindowThreadProcessId(handle, out int process);
        ElementLocator locator = new(() => process, id => id == process);
        AutomationElement root = AutomationElement.FromHandle(handle);
        CacheRequest request = ElementReader.Request(TreeScope.Element);
        foreach (ScreenScope scope in scopes)
        {
            Locator step = Locator.For(scope.Selector);
            if ((scope.IsDialog ? locator.Top(step, true, handle) : locator.Find(root, step)) is not { } next)
            {
                return new SelectorResult(SelectorStatus.ScopeMissing, []);
            }

            root = next;
        }

        ScreenControl[] matches =
            [.. ElementLocator.Outermost(locator.Matches(root, Locator.For(selector))).Select(item => Remember(item.GetUpdatedCache(request)))];
        return new SelectorResult(
            matches.Length switch { 0 => SelectorStatus.Waiting, 1 => SelectorStatus.Found, _ => SelectorStatus.Ambiguous }, matches);
    }

    public void Highlight(string window, IReadOnlyList<string> controls)
    {
        nint handle = Open(window);
        overlay.Show([.. controls.Select(control => Ask(handle, control, element => ElementReader.AreaOf(element.Current.BoundingRectangle), Rectangle.Empty))]);
    }

    /// <summary>
    /// The framework covers password fields, text fields, names that look private and the masks. All of that happens here, so the uncovered
    /// pixels never leave this process and never reach the disk.
    /// </summary>
    public byte[]? TakePicture(PictureRequest request)
    {
        nint handle = Open(request.Window);
        return request.Control is { } control
            ? Ask(handle, control, element => TakePicture(WindowOf(element, handle), element, request.Masks), null)
            : Answers.OrGone(() => TakePicture(handle, null, request.Masks), null);
    }

    private static byte[] TakePicture(nint window, AutomationElement? marked, IReadOnlyList<string> covered)
    {
        Desktop.GetWindowThreadProcessId(window, out int process);
        AutomationElement root = AutomationElement.FromHandle(window);

        // The framework refuses a picture without one of its masks. Here the field may be on another page of the application.
        string[] masks =
        [
            .. covered.Select(mask => mask.TrimStart('#')).Distinct()
                .Where(mask => root.FindFirst(TreeScope.Subtree, new PropertyCondition(AutomationElement.AutomationIdProperty, mask)) is not null),
        ];
        Frame frame = WindowCapture.Grab(window, process, masks, new BlackoutMasker());
        if (marked is not null)
        {
            NativeMethods.GetWindowRect(window, out NativeMethods.Bounds origin);
            Rectangle area = ElementReader.AreaOf(marked.Current.BoundingRectangle);
            area.Offset(-origin.Left, -origin.Top);
            PictureMark.Draw(frame, area);
        }

        return new PngImageEncoder().Encode(frame);
    }

    public string? ReadValue(string window, string control) => Ask(
        Open(window),
        control,
        element => !element.Current.IsPassword && element.TryGetCurrentPattern(ValuePattern.Pattern, out object pattern)
            ? ((ValuePattern)pattern).Current.Value
            : null,
        null);

    public IDisposable Record(string window, ScreenRecorder recorder)
    {
        nint handle = Open(window);
        overlay.Show([]);
        RecordingWatch watch = new(handle, recorder, worker, overlay);
        watch.Start();
        return watch;
    }

    public async Task<string?> PickAsync(string window, CancellationToken cancellationToken)
    {
        nint handle = await worker.InvokeAsync(() => Open(window), cancellationToken).ConfigureAwait(false);

        // The button to choose is in Visual Studio, which can cover the application.
        nint order = NativeMethods.KeepOnTop(handle);
        try
        {
            using ControlPicker picker = new(handle, worker, overlay);
            AutomationElement? found = await picker.RunAsync(cancellationToken).ConfigureAwait(false);
            return found is null ? null : await worker.InvokeAsync(
                () => Remember(found.GetUpdatedCache(ElementReader.Request(TreeScope.Element))).Id, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            NativeMethods.Reorder(handle, order);
        }
    }

    private ControlDetail? Read(nint window, AutomationElement element)
    {
        CacheRequest request = ElementReader.Request(TreeScope.Element);
        AutomationElement current = element.GetUpdatedCache(request);
        List<ScreenControl> around = [];
        ScreenControl? dialog = null;
        foreach (AutomationElement parent in ElementReader.ParentsOf(element, request).TakeWhile(item => item.Cached.NativeWindowHandle != (int)window))
        {
            // A control without its own window has the handle 0, and nobody owns that.
            if (Desktop.GetWindow(parent.Cached.NativeWindowHandle, NativeMethods.OwnerRelation) == window)
            {
                dialog = ElementReader.Describe(parent, hasChildren: true);
                break;
            }

            around.Add(ElementReader.Describe(parent, hasChildren: true));
        }

        around.Reverse();
        return new ControlDetail
        {
            Control = Remember(current),
            Ancestors = around,
            Dialog = dialog,
            Patterns = ElementReader.PatternsOf(current),
            IsReadOnly = ElementReader.IsReadOnly(current),
        };
    }

    /// <summary>Windows does not let a normal process read an elevated one. It also does not say what a protected one is.</summary>
    internal static bool CanRead(bool isElevated, bool? isOtherElevated) => isElevated || isOtherElevated == false;

    private static bool IsShown(nint window)
    {
        // Windows that hide this fact are shown, so the answer stays 0.
        NativeMethods.DwmGetWindowAttribute(window, NativeMethods.Cloaked, out int cloaked, sizeof(int));
        return IsShown(window, cloaked);
    }

    private static bool IsShown(nint window, int cloaked) =>
        Desktop.IsWindowVisible(window) && !Desktop.IsIconic(window)
        && Desktop.GetWindow(window, NativeMethods.OwnerRelation) == 0
        && (NativeMethods.GetWindowLong(window, NativeMethods.ExtendedStyle) & NativeMethods.ToolWindow) == 0
        && cloaked == 0;

    internal static string NameOf(int process) => Answers.OrGone(
        () =>
        {
            using Process found = Process.GetProcessById(process);
            return found.ProcessName;
        },
        string.Empty);

    private static nint Open(string window) =>
        nint.TryParse(window, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out nint handle) && Desktop.IsWindow(handle)
            ? handle
            : throw new EngineException(ProtocolErrorCodes.WindowGone, "The window does not exist any more.");

    /// <summary>The dialog of the main window that contains the control, or the main window.</summary>
    private static nint WindowOf(AutomationElement control, nint main) =>
        ElementReader.ParentsOf(control, ElementReader.Request(TreeScope.Element)).Prepend(control.GetUpdatedCache(ElementReader.Request(TreeScope.Element)))
            .Select(item => (nint)item.Cached.NativeWindowHandle)
            .FirstOrDefault(own => Desktop.GetWindow(own, NativeMethods.OwnerRelation) == main, main);

    private ScreenControl Remember(AutomationElement element)
    {
        if (known.Count >= mostKnown)
        {
            known.Clear();
        }

        ScreenControl control = ElementReader.Describe(element, TreeWalker.ControlViewWalker.GetFirstChild(element) is not null);
        known[control.Id] = element;
        return control;
    }

    /// <summary>Asks a control something. Returns <paramref name="gone"/> when it does not exist any more.</summary>
    private T Ask<T>(nint window, string control, Func<AutomationElement, T> question, T gone) =>
        Answers.OrGone(() => Find(window, control) is { } element ? question(element) : gone, gone);

    /// <summary>Tells whether the control is the window, or is inside it or one of its dialogs.</summary>
    private static bool IsIn(nint window, AutomationElement element)
    {
        CacheRequest request = ElementReader.Request(TreeScope.Element);
        return ElementReader.ParentsOf(element, request).Prepend(element.GetUpdatedCache(request))
            .Select(item => (nint)item.Cached.NativeWindowHandle)
            .Any(own => own == window || Desktop.GetWindow(own, NativeMethods.OwnerRelation) == window);
    }

    private AutomationElement? Find(nint window, string control)
    {
        if (known.Remove(control, out AutomationElement? element))
        {
            // The application can keep a control whose dialog closed, and it still answers. It is in no window any more, so it stays forgotten.
            if (!IsIn(window, element))
            {
                return null;
            }

            known[control] = element;
            return element;
        }

        int[] id = [.. control.Split('.').Select(part => int.TryParse(part, out int number) ? number : 0)];
        return AutomationElement.FromHandle(window).FindFirst(TreeScope.Subtree, new PropertyCondition(AutomationElement.RuntimeIdProperty, id));
    }
}
