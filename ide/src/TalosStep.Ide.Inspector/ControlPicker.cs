using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;
using TalosStep.Ide.Host.Inspection;

namespace TalosStep.Ide.Inspector;

/// <summary>
/// Lets the user choose a control with the pointer. While it runs, a click on the chosen window ends here, so the application does not
/// receive it. Esc ends it too.
/// </summary>
internal sealed class ControlPicker(nint window, IScreenWorker worker, OverlayThread overlay) : IDisposable
{
    private const int Interval = 100;

    private static readonly TimeSpan _limit = TimeSpan.FromMinutes(5);

    private readonly TaskCompletionSource<AutomationElement?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Windows calls these from its own code, so they must not be collected.
    private NativeMethods.HookCallback? onMouse;
    private NativeMethods.HookCallback? onKey;
    private nint mouse;
    private nint keyboard;
    private System.Windows.Forms.Timer? timer;
    private volatile AutomationElement? current;
    private int isReading;
    private bool isSwallowing;

    public async Task<AutomationElement?> RunAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_limit);
        using CancellationTokenRegistration registration = limit.Token.Register(() => result.TrySetResult(null));
        overlay.Post(Start);
        return await result.Task.ConfigureAwait(false);
    }

    public void Dispose()
    {
        overlay.Post(() =>
        {
            timer?.Dispose();
            NativeMethods.UnhookWindowsHookEx(mouse);
            NativeMethods.UnhookWindowsHookEx(keyboard);
        });
        overlay.Show([]);
    }

    private void Start()
    {
        nint module = NativeMethods.GetModuleHandle(0);
        onMouse = OnMouse;
        onKey = OnKey;
        mouse = NativeMethods.SetWindowsHookEx(NativeMethods.MouseHook, onMouse, module, 0);
        keyboard = NativeMethods.SetWindowsHookEx(NativeMethods.KeyboardHook, onKey, module, 0);
        timer = new System.Windows.Forms.Timer { Interval = Interval };
        timer.Tick += (_, _) => _ = FollowAsync();
        timer.Start();
    }

    internal nint OnMouse(int code, nint message, nint data)
    {
        if (code >= 0 && message == NativeMethods.LeftButtonDown && current is { } element && IsOverWindow())
        {
            isSwallowing = true;
            result.TrySetResult(element);
            return 1;
        }

        // The application must not receive half a click.
        if (code >= 0 && message == NativeMethods.LeftButtonUp && isSwallowing)
        {
            isSwallowing = false;
            return 1;
        }

        return NativeMethods.CallNextHookEx(mouse, code, message, data);
    }

    internal nint OnKey(int code, nint message, nint data)
    {
        if (code >= 0 && message == NativeMethods.KeyDown && Marshal.ReadInt32(data) == NativeMethods.EscapeKey)
        {
            result.TrySetResult(null);
            return 1;
        }

        return NativeMethods.CallNextHookEx(keyboard, code, message, data);
    }

    private bool IsOverWindow()
    {
        nint under = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(NativeMethods.Pointer()), NativeMethods.RootAncestor);
        return under == window || Desktop.GetWindow(under, NativeMethods.OwnerRelation) == window;
    }

    /// <summary>Asks one question at a time. A slow application only makes the outline late.</summary>
    private async Task FollowAsync()
    {
        if (Interlocked.Exchange(ref isReading, 1) != 0)
        {
            return;
        }

        // Without an answer, the control under the pointer closed. The next tick asks again.
        (AutomationElement? element, Rectangle area) = await worker.InvokeAsync(
            () => Answers.OrGone(ReadPointer, (null, Rectangle.Empty)), CancellationToken.None).ConfigureAwait(false);
        if (!result.Task.IsCompleted)
        {
            current = element;
            overlay.Show([area]);
        }

        Volatile.Write(ref isReading, 0);
    }

    private (AutomationElement? Element, Rectangle Area) ReadPointer()
    {
        if (!IsOverWindow())
        {
            return (null, Rectangle.Empty);
        }

        NativeMethods.Position position = NativeMethods.Pointer();

        // The text inside a button is an element too, but only the button is a control that a test can name.
        AutomationElement found = TreeWalker.ControlViewWalker.Normalize(AutomationElement.FromPoint(new System.Windows.Point(position.X, position.Y)));
        return (found, ElementReader.AreaOf(found.Current.BoundingRectangle));
    }
}
