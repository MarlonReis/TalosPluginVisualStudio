using System;
using System.Collections.Generic;
using System.ComponentModel;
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
internal sealed class WindowsScreen(IScreenWorker worker, OverlayThread overlay) : IScreen
{
    private const int MostItems = 500;
    private const int MostKnown = 20_000;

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
                    bool canRead = isElevated || NativeMethods.IsElevated(process) == false;
                    found.Add(new ScreenWindow(
                        window.ToString("X", CultureInfo.InvariantCulture), new string(text, 0, length), NameOf(process), process, canRead));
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

        try
        {
            if (Find(handle, parent) is not { } element)
            {
                return new ScreenChildrenResult([], true, false);
            }

            Stopwatch watch = Stopwatch.StartNew();
            List<ScreenControl> controls = [];
            TreeWalker walker = TreeWalker.ControlViewWalker;
            AutomationElement? child = walker.GetFirstChild(element, request);
            for (; child is not null && controls.Count < MostItems && watch.Elapsed < _levelTime; child = walker.GetNextSibling(child, request))
            {
                controls.Add(Remember(child));
            }

            return new ScreenChildrenResult(controls, false, child is not null);
        }
        catch (ElementNotAvailableException)
        {
            return new ScreenChildrenResult([], true, false);
        }
    }

    public ControlDetail? Read(string window, string control)
    {
        nint handle = Open(window);
        CacheRequest request = ElementReader.Request(TreeScope.Element);
        try
        {
            if (Find(handle, control) is not { } element)
            {
                return null;
            }

            AutomationElement current = element.GetUpdatedCache(request);
            List<ScreenControl> around = [];
            ScreenControl? dialog = null;
            foreach (AutomationElement parent in ElementReader.ParentsOf(element, request).TakeWhile(item => item.Cached.NativeWindowHandle != (int)handle))
            {
                nint own = parent.Cached.NativeWindowHandle;
                if (own != 0 && Desktop.GetWindow(own, NativeMethods.OwnerRelation) == handle)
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
        catch (ElementNotAvailableException)
        {
            return null;
        }
    }

    public SelectorResult Find(string window, string selector, IReadOnlyList<ScreenScope> scopes)
    {
        nint handle = Open(window);
        Desktop.GetWindowThreadProcessId(handle, out int process);
        ElementLocator locator = new(() => process, id => id == process);
        AutomationElement root = AutomationElement.FromHandle(handle);
        CacheRequest request = ElementReader.Request(TreeScope.Element);
        try
        {
            foreach (ScreenScope scope in scopes)
            {
                Locator step = Locator.For(scope.Selector);
                if ((scope.IsDialog ? locator.Top(step, true, handle) : locator.Find(root, step)) is not { } next)
                {
                    return new SelectorResult(SelectorStatus.ScopeMissing, []);
                }

                root = next;
            }
        }
        catch (InvalidOperationException exception) when (exception.Data["Code"] is "AmbiguousElement")
        {
            return new SelectorResult(SelectorStatus.ScopeAmbiguous, []);
        }

        ScreenControl[] matches =
            [.. ElementLocator.Outermost(locator.Matches(root, Locator.For(selector))).Select(item => Remember(item.GetUpdatedCache(request)))];
        return new SelectorResult(
            matches.Length switch { 0 => SelectorStatus.Waiting, 1 => SelectorStatus.Found, _ => SelectorStatus.Ambiguous }, matches);
    }

    public void Highlight(string window, IReadOnlyList<string> controls)
    {
        nint handle = Open(window);
        overlay.Show([.. controls.Select(control => AreaOf(handle, control)).Where(area => !area.IsEmpty)]);
    }

    /// <summary>
    /// The framework covers password fields, text fields, names that look private and the masks. All of that happens here, so the uncovered
    /// pixels never leave this process and never reach the disk.
    /// </summary>
    public byte[]? TakePicture(PictureRequest request)
    {
        nint handle = Open(request.Window);
        Desktop.GetWindowThreadProcessId(handle, out int process);
        AutomationElement? control = request.Control is { } id ? Find(handle, id) : null;
        nint shown = control is null ? handle : WindowOf(control, handle);
        try
        {
            AutomationElement root = AutomationElement.FromHandle(shown);

            // The framework refuses a picture without one of its masks. Here the field may be on another page of the application.
            string[] masks =
            [
                .. request.Masks.Select(mask => mask.TrimStart('#')).Distinct()
                    .Where(mask => root.FindFirst(TreeScope.Subtree, new PropertyCondition(AutomationElement.AutomationIdProperty, mask)) is not null),
            ];
            Frame frame = WindowCapture.Grab(shown, process, masks, new BlackoutMasker());
            if (control is not null && NativeMethods.GetWindowRect(shown, out NativeMethods.Bounds origin))
            {
                Rectangle area = ElementReader.AreaOf(control);
                area.Offset(-origin.Left, -origin.Top);
                PictureMark.Draw(frame, area);
            }

            return new PngImageEncoder().Encode(frame);
        }
        catch (Exception exception) when (exception is InfrastructureException or ElementNotAvailableException)
        {
            return null;
        }
    }

    public string? ReadValue(string window, string control)
    {
        AutomationElement? element = Find(Open(window), control);
        return element is { Current.IsPassword: false } && element.TryGetCurrentPattern(ValuePattern.Pattern, out object pattern)
            ? ((ValuePattern)pattern).Current.Value
            : null;
    }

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
        using ControlPicker picker = new(handle, worker, overlay);
        AutomationElement? found = await picker.RunAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? null : await worker.InvokeAsync(
            () => Remember(found.GetUpdatedCache(ElementReader.Request(TreeScope.Element))).Id, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsShown(nint window) =>
        Desktop.IsWindowVisible(window) && !Desktop.IsIconic(window)
        && Desktop.GetWindow(window, NativeMethods.OwnerRelation) == 0
        && (NativeMethods.GetWindowLong(window, NativeMethods.ExtendedStyle) & NativeMethods.ToolWindow) == 0
        && (NativeMethods.DwmGetWindowAttribute(window, NativeMethods.Cloaked, out int cloaked, sizeof(int)) != 0 || cloaked == 0);

    private static string NameOf(int process)
    {
        try
        {
            using Process found = Process.GetProcessById(process);
            return found.ProcessName;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return string.Empty;
        }
    }

    private static nint Open(string window) =>
        nint.TryParse(window, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out nint handle) && Desktop.IsWindow(handle)
            ? handle
            : throw new EngineException(ProtocolErrorCodes.WindowGone, "The window does not exist any more.");

    /// <summary>The dialog of the main window that contains the control, or the main window.</summary>
    private static nint WindowOf(AutomationElement control, nint main) =>
        ElementReader.ParentsOf(control, ElementReader.Request(TreeScope.Element)).Prepend(control.GetUpdatedCache(ElementReader.Request(TreeScope.Element)))
            .Select(item => (nint)item.Cached.NativeWindowHandle)
            .FirstOrDefault(own => own != 0 && Desktop.GetWindow(own, NativeMethods.OwnerRelation) == main, main);

    private ScreenControl Remember(AutomationElement element)
    {
        if (known.Count >= MostKnown)
        {
            known.Clear();
        }

        ScreenControl control = ElementReader.Describe(element, TreeWalker.ControlViewWalker.GetFirstChild(element) is not null);
        known[control.Id] = element;
        return control;
    }

    /// <summary>Returns null for a control that does not exist any more.</summary>
    private AutomationElement? Find(nint window, string control)
    {
        if (known.TryGetValue(control, out AutomationElement? element))
        {
            try
            {
                // Any question fails when the control is gone.
                _ = element.Current.ProcessId;
                return element;
            }
            catch (ElementNotAvailableException)
            {
                known.Remove(control);
                return null;
            }
        }

        int[] id = [.. control.Split('.').Select(part => int.TryParse(part, out int number) ? number : 0)];
        return AutomationElement.FromHandle(window).FindFirst(TreeScope.Subtree, new PropertyCondition(AutomationElement.RuntimeIdProperty, id));
    }

    private Rectangle AreaOf(nint window, string control)
    {
        try
        {
            return Find(window, control) is { } element ? ElementReader.AreaOf(element) : Rectangle.Empty;
        }
        catch (ElementNotAvailableException)
        {
            return Rectangle.Empty;
        }
    }
}
