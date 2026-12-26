using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Inspector.Tests;

/// <summary>Chooses controls with the real pointer.</summary>
[TestClass]
public sealed class ControlPickerTests : DesktopTest
{
    private const int KeyUp = 0x101;
    private const int LetterA = 65;

    /// <summary>The time that a person needs to look. The hooks start and the control under the pointer is read in it.</summary>
    private static readonly TimeSpan _look = TimeSpan.FromSeconds(1);
    private static readonly ScreenScope _address = new("Address", false);

    [TestMethod]
    public async Task PickingSwallowsTheClick()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        ScreenControl save = await FindAsync(window, "Save", _address);
        Assert.AreEqual(save.Id, await PickAsync(window, "Save", _address));

        ScreenScope dialog = new("Confirmation", true);
        ScreenControl text = await FindAsync(window, "Address saves: 0");
        Assert.AreEqual(text.Id, await PickAsync(window, "Address saves: 0", _address));
        AutomationElement root = AutomationElement.FromHandle(HandleOf(window));
        Assert.AreSame(root, await OnWorkerAsync(() => ElementReader.ControlOf(root)));
        Assert.AreEqual(SelectorStatus.ScopeMissing, (await OnWorkerAsync(() => Screen.Find(window, "Yes", [dialog]))).Status);

        // The dialogs of the window belong to it.
        await ClickAsync(window, "Save", _address);
        ScreenControl yes = await UntilAsync(() => Screen.Find(window, "Yes", [dialog]) is { Matches: [var found] } ? found : null);
        Assert.AreEqual(yes.Id, await PickAsync(window, "Yes", dialog));
    }

    [TestMethod]
    public async Task OtherWindowsReceiveTheirClicks()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        string other = await StartTestAppAsync("forms", "Forms");
        (int x, int y) = await MiddleOfAsync(other, "#save");
        Task<string?> pick = Screen.PickAsync(window, Token);
        Person.Move(x, y);
        await Task.Delay(_look, Token);

        // The person brings the other window forward, because the chosen one can cover it.
        NativeMethods.Raise(HandleOf(other));
        Person.Click(x, y);
        await UntilAsync(() => Screen.Find(other, "Clicked", []) is { Matches: [var found] } ? found : null);
        Assert.IsFalse(pick.IsCompleted);

        Person.Type("{ESC}");
        Assert.IsNull(await pick.WaitAsync(Token));
    }

    /// <summary>The button to choose is in Visual Studio, and that window can cover the application.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ACoveredWindowComesForward(bool isTopmost)
    {
        string window = await StartDemoAsync("--registration", "Registration");
        nint handle = HandleOf(window);
        AutomationElement element = AutomationElement.FromHandle(handle);
        ((WindowPattern)element.GetCurrentPattern(WindowPattern.Pattern)).WaitForInputIdle(5000);
        if (isTopmost)
        {
            Assert.IsTrue(SetWindowPos(handle, -1, 0, 0, 0, 0, 0x13));
        }

        string other = await StartTestAppAsync("forms", "Forms");
        AutomationElement cover = AutomationElement.FromHandle(HandleOf(other));
        System.Windows.Rect place = element.Current.BoundingRectangle;
        ((TransformPattern)cover.GetCurrentPattern(TransformPattern.Pattern)).Move(place.X, place.Y);
        NativeMethods.Raise(HandleOf(other));

        ScreenControl save = await FindAsync(window, "Save", _address);
        Assert.AreEqual(save.Id, await PickAsync(window, "Save", _address));
        Assert.AreEqual(isTopmost, (NativeMethods.GetWindowLong(handle, NativeMethods.ExtendedStyle) & NativeMethods.Topmost) != 0);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    /// <summary>A slow application makes the mark late. A mark that comes after the end would stay on the screen.</summary>
    [TestMethod]
    public async Task AnAnswerAfterTheEndIsIgnored()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        (int x, int y) = await MiddleOfAsync(window, "Save", _address);
        Person.Move(x, y);
        using CancellationTokenSource stop = new();
        Task<string?> pick = Screen.PickAsync(window, stop.Token);
        await Task.Delay(_look, Token);
        using ManualResetEventSlim release = new();
        Task<bool> busy = OnWorkerAsync(() => release.Wait(TimeSpan.FromSeconds(30)));
        await Task.Delay(_look, Token);
        await stop.CancelAsync();
        Assert.IsNull(await pick.WaitAsync(Token));

        release.Set();
        Assert.IsTrue(await busy);
        Assert.IsTrue(await OnWorkerAsync(() => true));
        await OverlayAsync();
    }

    /// <summary>Some applications answer with the panel for every place in it.</summary>
    [TestMethod]
    public async Task ThePlaceInAPanelLeadsToTheControlInside()
    {
        string window = await StartTestAppAsync("forms", "Forms");
        (int x, int y) = await MiddleOfAsync(window, "#deep");
        AutomationElement root = AutomationElement.FromHandle(HandleOf(window));
        AutomationElement panel = await OnWorkerAsync(() => root.FindFirst(
            TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "outer")));
        Assert.AreEqual("deep", await OnWorkerAsync(() => ElementReader.InsideOf(panel, new System.Windows.Point(x, y)).Current.AutomationId));

        // The corner of the panel holds nothing else.
        System.Windows.Rect area = await OnWorkerAsync(() => panel.Current.BoundingRectangle);
        System.Windows.Point corner = new(area.Left + 1, area.Top + 1);
        Assert.AreEqual("outer", await OnWorkerAsync(() => ElementReader.InsideOf(panel, corner).Current.AutomationId));
    }

    /// <summary>The mark of a slow application is still on the last control when the person clicks the next one.</summary>
    [TestMethod]
    public async Task AClickChoosesTheControlUnderItInASlowApplication()
    {
        string window = await StartTestAppAsync("forms", "Forms");
        ScreenControl pin = await FindAsync(window, "#pin");
        (int x, int y) = await MiddleOfAsync(window, "#save");
        (int pinX, int pinY) = await MiddleOfAsync(window, "#pin");
        Person.Move(x, y);
        Task<string?> pick = Screen.PickAsync(window, Token);
        await Task.Delay(_look, Token);
        using ManualResetEventSlim release = new();
        Task<bool> busy = OnWorkerAsync(() => release.Wait(TimeSpan.FromSeconds(30)));
        Person.Move(pinX, pinY);
        Person.Click(pinX, pinY);
        release.Set();
        Assert.IsTrue(await busy);
        Assert.AreEqual(pin.Id, await pick.WaitAsync(Token));
    }

    /// <summary>What the picker does not need goes on to the next program.</summary>
    [TestMethod]
    public void OtherInputGoesOn()
    {
        using ControlPicker picker = new(1, Worker, Overlay);
        Assert.AreEqual(0, picker.OnMouse(-1, NativeMethods.LeftButtonDown, 0));
        Assert.AreEqual(0, picker.OnMouse(-1, NativeMethods.LeftButtonUp, 0));
        Assert.AreEqual(0, picker.OnMouse(0, NativeMethods.LeftButtonDown, 0));
        Assert.AreEqual(0, picker.OnMouse(0, NativeMethods.LeftButtonUp, 0));
        nint key = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(key, LetterA);
            Assert.AreEqual(0, picker.OnKey(-1, NativeMethods.KeyDown, key));
            Assert.AreEqual(0, picker.OnKey(0, KeyUp, key));
            Assert.AreEqual(0, picker.OnKey(0, NativeMethods.KeyDown, key));
            Marshal.WriteInt32(key, NativeMethods.EscapeKey);
            Assert.AreEqual(1, picker.OnKey(0, NativeMethods.KeyDown, key));
        }
        finally
        {
            Marshal.FreeHGlobal(key);
        }
    }

    private async Task<string?> PickAsync(string window, string selector, ScreenScope scope)
    {
        (int x, int y) = await MiddleOfAsync(window, selector, scope);
        Task<string?> pick = Screen.PickAsync(window, Token);
        Person.Move(x, y);
        await Task.Delay(_look, Token);
        Person.Click(x, y);
        return await pick.WaitAsync(Token);
    }
}
