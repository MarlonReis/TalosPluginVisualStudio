using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Host.Inspection;
using TalosStep.Ide.Protocol;
using Forms = System.Windows.Forms;

namespace TalosStep.Ide.Inspector.Tests;

[TestClass]
public sealed class WindowsScreenTests : DesktopTest
{
    private const string Secret = "hunter2-secret";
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

        await session.HighlightAsync(new HighlightRequest(window, [save.Id]), Token);
        await FindAsync(window, "Address saves: 0");
        await FindAsync(window, "Contact saves: 0");
    }

    /// <summary>The inspector and the driver must give the same answer, in both kinds of application.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TheDriverFindsTheSameControls(bool isWpf)
    {
        string window = isWpf ? await StartDemoAsync("--controls", "Controls") : await OpenFormAsync(CreateForm);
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

    /// <summary>Looks for the password in what the inspector returns, writes and draws.</summary>
    [TestMethod]
    public async Task APasswordNeverLeavesTheApplication()
    {
        string window = await OpenFormAsync(CreateForm);
        using InspectorSession session = new(Screen, Worker, TimeSpan.FromSeconds(15));
        ScreenControl pin = await FindAsync(window, "#pin");
        Assert.IsTrue(pin.IsPassword);
        await session.StartRecordingAsync(new StartRecordingRequest(window, []), Token);
        await ClickAsync(window, "#pin");
        Person.Type("abc");
        await ClickAsync(window, "Save");
        await UntilRecordedAsync(session, TestCommand.Click);
        Assert.AreEqual("Fill #pin, Click Save", StepsOf(session.ReadRecording()));

        string answers = JsonSerializer.Serialize(session.ReadRecording())
            + JsonSerializer.Serialize(await session.InspectAsync(new ScreenControlRequest(window, pin.Id), Token));
        Assert.IsFalse(answers.Contains(Secret, StringComparison.Ordinal) || answers.Contains("abc", StringComparison.Ordinal));
        Assert.IsTrue(session.ReadRecording().Steps.Single(step => step.Command == TestCommand.Fill).IsSecret);
        Assert.IsNull(await OnWorkerAsync(() => Screen.ReadValue(window, pin.Id)));

        // The covered area has one color only, whatever the field shows.
        byte[] png = (await session.TakePictureAsync(new PictureRequest(window, null, ["user"]), Token)).Png!;
        using MemoryStream stream = new(png);
        using System.Drawing.Bitmap picture = new(stream);
        (int x, int y) = await OnWorkerAsync(() =>
        {
            AutomationElement root = AutomationElement.FromHandle(nint.Parse(window, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture));
            System.Windows.Rect field = root.FindFirst(TreeScope.Subtree, new PropertyCondition(AutomationElement.AutomationIdProperty, "pin")).Current.BoundingRectangle;
            System.Windows.Rect all = root.Current.BoundingRectangle;
            return ((int)(field.X - all.X), (int)(field.Y - all.Y));
        });
        Assert.AreEqual(1, Enumerable.Range(x + 4, 60).Select(column => picture.GetPixel(column, y + 8).ToArgb()).Distinct().Count());
    }

    [TestMethod]
    public async Task ARecordingHasOneStepForEachAction()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        using InspectorSession session = new(Screen, Worker, TimeSpan.FromSeconds(15));
        await session.StartRecordingAsync(new StartRecordingRequest(window, []), Token);

        await ClickAsync(window, "Save", _address);
        await UntilAsync(() => Screen.Find(window, "Yes", [new ScreenScope("Confirmation", true)]) is { Status: SelectorStatus.Found } found ? found : null);

        // A person reads the question first. The recorder learns the new dialog in that time.
        await Task.Delay(1000, Token);
        await ClickAsync(window, "Yes", new ScreenScope("Confirmation", true));
        ScreenControl saved = await UntilAsync(() => Screen.Find(window, "Address saved", []).Matches.SingleOrDefault());
        RecordingState state = await session.AddCheckAsync(new AddCheckRequest(saved.Id, TestCommand.ShouldDisplay), Token);
        session.StopRecording();

        Assert.AreEqual("Click Save, Click Yes, ShouldDisplay", StepsOf(state), string.Join(", ", state.Doubts));
        Assert.AreEqual("Confirmation", state.Steps[1].Scopes.Single(scope => scope.IsDialog).Selector.TrimStart('#'));
        Assert.IsTrue(state.HasCheck);
    }

    [TestMethod]
    public async Task PickingSwallowsTheClick()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        ScreenControl save = await FindAsync(window, "Save", _address);
        Task<string?> pick = Screen.PickAsync(window, Token);
        await ClickUntilAsync(window, pick);

        Assert.AreEqual(save.Id, await pick);
        await FindAsync(window, "Address saves: 0");
        Assert.AreEqual(SelectorStatus.ScopeMissing, (await OnWorkerAsync(() => Screen.Find(window, "Yes", [new ScreenScope("Confirmation", true)]))).Status);

        using CancellationTokenSource stop = new();
        Task<string?> cancelled = Screen.PickAsync(window, stop.Token);
        await stop.CancelAsync();
        Assert.IsNull(await cancelled);
    }

    /// <summary>A frozen application ends the call, not the editor.</summary>
    [TestMethod]
    public async Task AFrozenApplicationEndsTheCall()
    {
        using ManualResetEventSlim release = new();
        string window = await OpenFormAsync(() =>
        {
            Forms.Form form = CreateForm();
            Forms.Timer timer = new() { Interval = 300 };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                release.Wait();
            };
            timer.Start();
            return form;
        });
        await Task.Delay(600, Token);
        using InspectorSession session = new(Screen, Worker, TimeSpan.FromSeconds(1));
        try
        {
            EngineException failure = await Assert.ThrowsExactlyAsync<EngineException>(() => session.TestAsync(new SelectorRequest(window, "Save", []), Token));
            Assert.AreEqual(ProtocolErrorCodes.ScreenStalled, failure.ErrorCode);
            await session.Stalled.WaitAsync(Token);
        }
        finally
        {
            release.Set();
        }
    }

    private static string StepsOf(RecordingState state) =>
        string.Join(", ", state.Steps.Select(step => step.Command == TestCommand.ShouldDisplay ? "ShouldDisplay" : $"{step.Command} {step.Selector}"));

    /// <summary>A test that fails here says what the recorder has.</summary>
    private async Task UntilRecordedAsync(InspectorSession session, TestCommand command)
    {
        for (int attempt = 0; session.ReadRecording() is var state && state.Steps.All(step => step.Command != command); attempt++)
        {
            Assert.IsLessThan(200, attempt, $"Steps: {StepsOf(state)}. Doubts: {string.Join(", ", state.Doubts)}.");
            await Task.Delay(50, Token);
        }
    }

    /// <summary>The hook starts a moment after the call, and it needs the pointer over the control first.</summary>
    private async Task ClickUntilAsync(string window, Task<string?> pick)
    {
        int[] id = [.. (await FindAsync(window, "Save", _address)).Id.Split('.').Select(int.Parse)];
        System.Windows.Point point = await OnWorkerAsync(() =>
            AutomationElement.FromHandle(nint.Parse(window, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture))
                .FindFirst(TreeScope.Subtree, new PropertyCondition(AutomationElement.RuntimeIdProperty, id)).GetClickablePoint());
        Person.Move((int)point.X, (int)point.Y);
        await Task.Delay(1000, Token);
        Person.Click((int)point.X, (int)point.Y);
        await pick.WaitAsync(Token);
    }

    private static Forms.Form CreateForm()
    {
        Forms.Form form = new() { Text = "Forms", Name = "forms", Width = 420, Height = 320, TopMost = true };
        Forms.GroupBox address = new() { Name = "panelA", Text = "Address", Top = 90, Width = 180, Height = 80 };
        address.Controls.Add(new Forms.Button { Name = "sameA", Text = "Same", Top = 30, Left = 10 });
        Forms.GroupBox contact = new() { Name = "panelB", Text = "Contact", Top = 90, Left = 200, Width = 180, Height = 80 };
        contact.Controls.Add(new Forms.Button { Name = "sameB", Text = "Same", Top = 30, Left = 10 });
        form.Controls.AddRange(
        [
            new Forms.TextBox { Name = "user", Top = 10, Left = 10, Width = 150 },
            new Forms.TextBox { Name = "pin", Top = 45, Left = 10, Width = 150, UseSystemPasswordChar = true, Text = Secret },
            address,
            contact,
            new Forms.Button { Name = "save", Text = "Save", Top = 200, Left = 10 },
        ]);
        return form;
    }
}
