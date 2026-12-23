using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Host.Inspection;
using TalosStep.Ide.Protocol;

[assembly: DoNotParallelize]

namespace TalosStep.Ide.Inspector.Tests;

/// <summary>Opens a real window and an inspector for it. Every test needs a desktop where a user is signed in.</summary>
public abstract class DesktopTest
{
    private readonly List<Action> cleanup = [];
    private protected ScreenWorker Worker { get; } = new();

    private protected OverlayThread Overlay { get; } = new();

    private protected WindowsScreen Screen { get; private set; } = null!;

    public TestContext TestContext { get; set; } = null!;

    protected CancellationToken Token => TestContext.CancellationToken;

    [TestInitialize]
    public void RequireDesktop()
    {
        if (!Environment.UserInteractive)
        {
            Assert.Inconclusive("Pending: this test needs an interactive desktop.");
        }

        Screen = new WindowsScreen(Worker, Overlay);
    }

    [TestCleanup]
    public void Close()
    {
        cleanup.Reverse();
        cleanup.ForEach(action => action());
        Overlay.Dispose();
    }

    /// <summary>Starts the example application and returns its window.</summary>
    protected async Task<string> StartDemoAsync(string argument, string title)
    {
        string path = typeof(DesktopTest).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "Demo").Value!;
        ProcessStartInfo start = new(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path) };
        start.ArgumentList.Add(argument);
        Process process = Process.Start(start)!;
        cleanup.Add(() =>
        {
            using (process)
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    process.WaitForExit();
                }
            }
        });
        return (await UntilAsync(() => Screen.ListWindows().FirstOrDefault(item => item.ProcessId == process.Id && item.Title == title))).Id;
    }

    /// <summary>Opens a Windows Forms window in this process, on its own thread.</summary>
    private protected async Task<string> OpenFormAsync(Func<System.Windows.Forms.Form> create)
    {
        TaskCompletionSource<System.Windows.Forms.Form> shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            using System.Windows.Forms.Form form = create();
            form.Shown += (_, _) => shown.SetResult(form);
            System.Windows.Forms.Application.Run(form);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        System.Windows.Forms.Form opened = await shown.Task.WaitAsync(Token);
        cleanup.Add(() =>
        {
            opened.BeginInvoke(opened.Close);
            thread.Join();
        });
        return opened.Invoke(() => opened.Handle).ToString("X", CultureInfo.InvariantCulture);
    }

    private protected Task<T> OnWorkerAsync<T>(Func<T> action) => Worker.InvokeAsync(action, Token);

    /// <summary>Asks until there is an answer. The limit of the test ends it.</summary>
    private protected async Task<T> UntilAsync<T>(Func<T?> read)
        where T : class
    {
        while (true)
        {
            if (await OnWorkerAsync(read) is { } found)
            {
                return found;
            }

            await Task.Delay(50, Token);
        }
    }

    private protected async Task<ScreenControl> FindAsync(string window, string selector, params ScreenScope[] scopes) =>
        (await OnWorkerAsync(() => Screen.Find(window, selector, scopes))).Matches.Single();

    /// <summary>The person of these tests. The inspector itself has no code that sends input.</summary>
    private protected async Task ClickAsync(string window, string selector, params ScreenScope[] scopes)
    {
        ScreenControl control = await FindAsync(window, selector, scopes);
        int[] id = [.. control.Id.Split('.').Select(part => int.Parse(part, CultureInfo.InvariantCulture))];
        (int x, int y) = await OnWorkerAsync(() =>
        {
            // The middle, as a person does. A password field of Windows Forms does not always offer a clickable point.
            System.Windows.Rect area = AutomationElement.FromHandle(nint.Parse(window, NumberStyles.HexNumber, CultureInfo.InvariantCulture))
                .FindFirst(TreeScope.Subtree, new PropertyCondition(AutomationElement.RuntimeIdProperty, id)).Current.BoundingRectangle;
            return ((int)(area.X + (area.Width / 2)), (int)(area.Y + (area.Height / 2)));
        });
        Person.Click(x, y);
    }

    private protected static class Person
    {
        private const uint LeftDown = 0x0002;
        private const uint LeftUp = 0x0004;

        public static void Move(int x, int y) => Assert.IsTrue(SetCursorPos(x, y));

        public static void Click(int x, int y)
        {
            Move(x, y);
            mouse_event(LeftDown, 0, 0, 0, 0);
            mouse_event(LeftUp, 0, 0, 0, 0);
        }

        public static void Type(string text) => System.Windows.Forms.SendKeys.SendWait(text);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint flags, int x, int y, uint data, nuint extra);
    }
}
