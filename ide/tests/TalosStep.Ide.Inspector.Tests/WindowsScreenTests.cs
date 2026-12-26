using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Automation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Host.Inspection;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Inspector.Tests;

[TestClass]
public sealed class WindowsScreenTests : DesktopTest
{
    private static readonly ScreenScope _address = new("Address", false);

    /// <summary>The acceptance case: two "Save" buttons in the example application.</summary>
    [TestMethod]
    [TestProperty("Requirement", "IDE-008")]
    public async Task TwoSaveButtonsNeedTheirPanel()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        using InspectorSession session = new(Screen, Worker, TimeSpan.FromSeconds(15));

        SelectorResult both = await session.TestAsync(new SelectorRequest(window, "Save", []), Token);
        Assert.AreEqual((SelectorStatus.Ambiguous, 2), (both.Status, both.Matches.Count));

        ScreenControl save = await FindAsync(window, "Save", _address);
        InspectionResult found = await session.InspectAsync(new ScreenControlRequest(window, save.Id), Token);
        SelectorSuggestion first = found.Suggestions[0];
        Assert.AreEqual(("Save", "Address"), (first.Selector, first.Scopes.Single().Selector.TrimStart('#')));
        CollectionAssert.Contains(found.Commands.ToArray(), "Click");

        await FindAsync(window, "Address saves: 0");
        await FindAsync(window, "Contact saves: 0");
    }

    /// <summary>The inspector and the driver must give the same answer, in both kinds of application.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TheDriverFindsTheSameControls(bool isWpf)
    {
        string window = isWpf ? await StartDemoAsync("--controls", "Controls") : await StartTestAppAsync("forms", "Forms");
        string[] selectors = isWpf
            ? ["#Name", "Name", "#Countries", "Countries", "#Agree", "Peru", "#Missing", "State"]
            : ["#user", "Save", "#panelA", "Address", "#Missing", "Same"];
        foreach (string selector in selectors)
        {
            SelectorStatus expected = await OnWorkerAsync(() =>
            {
                nint handle = nint.Parse(window, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
                AutomationElement root = AutomationElement.FromHandle(handle);
                int process = root.Current.ProcessId;
                try
                {
                    return new ElementLocator(() => process, id => id == process).Find(root, Locator.For(selector)) is null
                        ? SelectorStatus.Waiting
                        : SelectorStatus.Found;
                }
                catch (InvalidOperationException)
                {
                    return SelectorStatus.Ambiguous;
                }
            });

            Assert.AreEqual(expected, (await OnWorkerAsync(() => Screen.Find(window, selector, []))).Status, selector);
        }
    }

    [TestMethod]
    public async Task TheTreeOpensLevelByLevel()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        ScreenChildrenResult root = await OnWorkerAsync(() => Screen.ListChildren(window, null));
        ScreenChildrenResult children = await OnWorkerAsync(() => Screen.ListChildren(window, root.Controls.Single().Id));

        Assert.IsTrue(root.Controls.Single().HasChildren);
        CollectionAssert.IsSubsetOf(new[] { "Address", "Contact" }, children.Controls.Select(item => item.Name).ToArray());
        Assert.IsTrue((await OnWorkerAsync(() => Screen.ListChildren(window, "1.2.3"))).IsGone);
        Assert.IsNull(await OnWorkerAsync(() => Screen.Read(window, "1.2.3")));
    }

    /// <summary>A frozen application ends the call, not the editor.</summary>
    [TestMethod]
    public async Task AFrozenApplicationEndsTheCall()
    {
        string window = await StartTestAppAsync("frozen", "Forms");
        await Task.Delay(1000, Token);
        using InspectorSession session = new(Screen, Worker, TimeSpan.FromSeconds(1));

        EngineException failure = await Assert.ThrowsExactlyAsync<EngineException>(() => session.TestAsync(new SelectorRequest(window, "Save", []), Token));
        Assert.AreEqual(ProtocolErrorCodes.ScreenStalled, failure.ErrorCode);
        await session.Stalled.WaitAsync(Token);
    }

    [TestMethod]
    public async Task ADialogIsPartOfItsWindow()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        await ClickAsync(window, "Save", _address);
        ScreenScope dialog = new("Confirmation", true);
        ScreenControl yes = await UntilAsync(() => Screen.Find(window, "Yes", [dialog]).Matches.SingleOrDefault());

        ControlDetail? detail = await OnWorkerAsync(() => Screen.Read(window, yes.Id));
        Assert.AreEqual("Confirmation", detail!.Dialog!.Name);
        byte[]? png = await OnWorkerAsync(() => Screen.TakePicture(new PictureRequest(window, yes.Id, [])));
        using (Bitmap picture = Open(png))
        {
            // The picture is the dialog, which is smaller than the window, with a frame around the button.
            Assert.IsLessThan(400, picture.Width);
            Assert.IsTrue(HasFrame(picture));
        }

        // The dialog closes, and its button with it.
        await ClickAsync(window, "Yes", dialog);
        await UntilAsync(() => Screen.Find(window, "Address saved", []).Matches.SingleOrDefault());
        Assert.IsNull(await OnWorkerAsync(() => Screen.Read(window, yes.Id)));
        Assert.IsTrue((await OnWorkerAsync(() => Screen.ListChildren(window, yes.Id))).IsGone);
        Assert.IsNull(await OnWorkerAsync(() => Screen.TakePicture(new PictureRequest(window, yes.Id, []))));
        Assert.AreEqual(SelectorStatus.ScopeMissing, (await OnWorkerAsync(() => Screen.Find(window, "Yes", [dialog]))).Status);
        Assert.AreEqual(SelectorStatus.ScopeAmbiguous, (await OnWorkerAsync(() => Screen.Find(window, "Yes", [new ScreenScope("Save", false)]))).Status);
    }

    [TestMethod]
    public async Task APictureNeedsAWindowOnTheScreen()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        ScreenControl save = await FindAsync(window, "Save", _address);
        using (Bitmap picture = Open(await OnWorkerAsync(() => Screen.TakePicture(new PictureRequest(window, save.Id, ["#Missing"])))))
        {
            Assert.IsTrue(HasFrame(picture));
        }

        using (Bitmap picture = Open(await OnWorkerAsync(() => Screen.TakePicture(new PictureRequest(window, null, [])))))
        {
            Assert.IsFalse(HasFrame(picture));
        }

        Person.Minimize(HandleOf(window));
        await UntilAsync(() => Screen.ListWindows().Any(item => item.Id == window) ? null : window);
        Assert.IsNull(await OnWorkerAsync(() => Screen.TakePicture(new PictureRequest(window, null, []))));
    }

    [TestMethod]
    public async Task MarksFollowTheChosenControls()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        ScreenControl[] saves = [.. (await OnWorkerAsync(() => Screen.Find(window, "Save", []))).Matches];
        Assert.HasCount(2, saves);
        foreach (string[] chosen in new string[][] { [saves[0].Id, saves[1].Id], [saves[0].Id, "1.2.3"], [saves[1].Id], [] })
        {
            await OnWorkerAsync(() =>
            {
                Screen.Highlight(window, chosen);
                return true;
            });
            await OverlayAsync();
            int marks = await OnWorkerAsync(CountMarks);
            Assert.AreEqual(chosen.Count(id => id != "1.2.3"), marks);
        }
    }

    [TestMethod]
    public async Task AMarkGoesAwayByItself()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        ScreenControl save = (await OnWorkerAsync(() => Screen.Find(window, "Save", []))).Matches[0];
        await OnWorkerAsync(() =>
        {
            Screen.Highlight(window, [save.Id]);
            return true;
        });
        await OverlayAsync();
        Assert.AreEqual(1, await OnWorkerAsync(CountMarks));

        await UntilAsync(() => CountMarks() == 0 ? window : null);
    }

    [TestMethod]
    public async Task OnlyATextFieldHasAValue()
    {
        string window = await StartDemoAsync("--controls", "Controls");
        ScreenControl name = await FindAsync(window, "#Name"), locked = await FindAsync(window, "#Locked"), notice = await FindAsync(window, "#Notice");

        Assert.AreEqual("initial", await OnWorkerAsync(() => Screen.ReadValue(window, name.Id)));
        Assert.IsNull(await OnWorkerAsync(() => Screen.ReadValue(window, notice.Id)));
        Assert.IsFalse((await OnWorkerAsync(() => Screen.Read(window, name.Id)))!.IsReadOnly);
        Assert.IsTrue((await OnWorkerAsync(() => Screen.Read(window, locked.Id)))!.IsReadOnly);
    }

    /// <summary>It forgets controls after a limit, and then Windows searches for them again.</summary>
    [TestMethod]
    public async Task AForgottenControlIsFoundAgain()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        WindowsScreen small = new(Worker, Overlay, mostKnown: 1);
        ScreenControl root = (await OnWorkerAsync(() => small.ListChildren(window, null))).Controls.Single();
        ScreenControl first = (await OnWorkerAsync(() => small.ListChildren(window, root.Id))).Controls[0];

        Assert.AreEqual(first, (await OnWorkerAsync(() => small.Read(window, first.Id)))!.Control);
    }

    [TestMethod]
    [DataRow("no number")]
    [DataRow("1")]
    public async Task AWindowThatIsGoneHasItsOwnError(string window)
    {
        EngineException failure = await Assert.ThrowsExactlyAsync<EngineException>(() => OnWorkerAsync(() => Screen.ListChildren(window, null)));
        Assert.AreEqual(ProtocolErrorCodes.WindowGone, failure.ErrorCode);
    }

    [TestMethod]
    public async Task TheListHasNoWindowOfThisProcess()
    {
        string own = await OpenFormAsync(() => new System.Windows.Forms.Form { Text = "Own" });
        Assert.DoesNotContain(own, (await OnWorkerAsync(Screen.ListWindows)).Select(item => item.Id));
    }

    private static int CountMarks()
    {
        int count = 0;
        char[] name = new char[1];
        NativeMethods.EnumWindows(
            (window, _) =>
            {
                Desktop.GetWindowThreadProcessId(window, out int process);
                const int Marks = 0x20 | 0x08000000 | NativeMethods.ToolWindow;
                count += process == Environment.ProcessId && Desktop.IsWindowVisible(window) && NativeMethods.GetWindowText(window, name, name.Length) == 0
                    && (NativeMethods.GetWindowLong(window, NativeMethods.ExtendedStyle) & Marks) == Marks ? 1 : 0;
                return true;
            },
            0);
        return count;
    }

    private static Bitmap Open(byte[]? png)
    {
        Assert.IsNotNull(png);
        return new Bitmap(new MemoryStream(png));
    }

    private static bool HasFrame(Bitmap picture) => Enumerable.Range(0, picture.Width)
        .Any(x => Enumerable.Range(0, picture.Height).Any(y => picture.GetPixel(x, y).ToArgb() == Color.OrangeRed.ToArgb()));
}
