using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Recorder;
using TalosStep.Ide.Host.Inspection;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Inspector.Tests;

/// <summary>Uses the mouse and the keyboard as a person does, and reads what the recorder understood.</summary>
[TestClass]
public sealed class RecordingTests : DesktopTest
{
    private const string Secret = "hunter2-secret";
    private static readonly ScreenScope _address = new("Address", false);

    /// <summary>Looks for the password in what the inspector returns, writes and draws.</summary>
    [TestMethod]
    public async Task APasswordNeverLeavesTheApplication()
    {
        string window = await StartTestAppAsync("forms", "Forms");
        using InspectorSession session = new(Screen, Worker, TimeSpan.FromSeconds(15));
        ScreenControl pin = await FindAsync(window, "#pin");
        Assert.IsTrue(pin.IsPassword);
        await session.StartRecordingAsync(new StartRecordingRequest(window, []), Token);
        await ClickAsync(window, "#pin");
        Person.Type("abc");
        await ClickAsync(window, "Save");
        await UntilAsync(session, TestCommand.Click);
        Assert.AreEqual("Fill pin, Click save", StepsOf(session.ReadRecording()));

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
            AutomationElement root = AutomationElement.FromHandle(HandleOf(window));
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
    public async Task EachKindOfActionHasItsCommand()
    {
        string window = await StartTestAppAsync("choices", "Choices");
        using InspectorSession session = new(Screen, Worker, TimeSpan.FromSeconds(15));
        await session.StartRecordingAsync(new StartRecordingRequest(window, []), Token);

        await ClickAsync(window, "#street");
        Person.Type("x");
        await UntilAsync(session, TestCommand.Fill);
        await ClickAsync(window, "Large");
        await UntilAsync(session, TestCommand.Select);

        // The third click brings back the state that is neither on nor off, which no command can set.
        for (int count = 0; count < 3; count++)
        {
            await ClickAsync(window, "#agree");
            await Task.Delay(600, Token);
        }

        await UntilAsync(session, TestCommand.SetChecked);
        (int x, int y) = await MiddleOfAsync(window, "#scroller");
        Person.Move(x, y);
        Person.TurnWheelDown();
        await Task.Delay(1000, Token);
        await ClickAsync(window, "Row 4");
        await UntilAsync(session, TestCommand.Click);
        RecordingState state = session.ReadRecording();
        Assert.AreEqual("Fill street, Select sizes, SetChecked agree, Scroll scroller, Click row4", StepsOf(state), string.Join(", ", state.Doubts));
        CollectionAssert.AreEqual(new[] { null, "Large", "true" }, state.Steps.Take(3).Select(step => step.Argument).ToArray());
        Assert.IsTrue(session.ReadRecording().Steps[0].NeedsValue);
    }

    /// <summary>A change that the person did not make is a doubt, and so is an action that no command can repeat.</summary>
    [TestMethod]
    public async Task WhatTheApplicationDoesIsADoubt()
    {
        string window = await StartTestAppAsync("choices", "Choices");
        using InspectorSession session = new(Screen, Worker, TimeSpan.FromSeconds(15));
        await session.StartRecordingAsync(new StartRecordingRequest(window, []), Token);

        await ClickAsync(window, "Reset");
        await UntilAsync(session, state => state.Steps.Count == 1 && state.Doubts.Count == 2);
        RecordingState reset = session.ReadRecording();
        Assert.AreEqual("Click reset", StepsOf(reset));
        CollectionAssert.AreEquivalent(new[] { TestCommand.Select, TestCommand.Click }, reset.Doubts.Select(doubt => doubt.Command).ToArray());
        Assert.IsTrue(reset.Doubts.All(doubt => doubt.Reason == DoubtReason.NotByPerson));

        // A control that a company made. The one that is a document has a text, and the selection of both has no list.
        await ClickAsync(window, "#chip");
        await ClickAsync(window, "#page");
        await UntilAsync(session, state => state.Steps.Count == 2 && state.Doubts.Count == 3);
        Assert.AreEqual("Click reset, Fill page", StepsOf(session.ReadRecording()));
    }

    [TestMethod]
    public void AnEventWithoutItsControlIsIgnored() => RecordingWatch.Handle(null, _ => Assert.Fail("There is no control."));

    /// <summary>Windows does not name the button of a dialog that closed before the event.</summary>
    [TestMethod]
    public async Task AClickWithoutItsButtonIsTheOneUnderThePointer()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        ScreenRecorder recorder = new([]);
        using RecordingWatch watch = new(HandleOf(window), recorder, Worker, Overlay);
        await OnWorkerAsync(() =>
        {
            watch.Start();
            return true;
        });
        await OverlayAsync();
        (int x, int y) = await MiddleOfAsync(window, "Save", _address);
        Person.Move(0, 0);
        watch.OnInvoked(null, null!);
        Assert.AreEqual("", StepsOf(recorder.Read()));

        Person.Move(x, y);
        Person.TurnWheelDown();
        watch.OnInvoked(null, null!);
        watch.OnInvoked(null, null!);
        Assert.AreEqual("Click Save, Click Save", StepsOf(recorder.Read()));
    }

    /// <summary>What was recorded stays when the application ends, also while the recorder reads the window.</summary>
    [TestMethod]
    public async Task TheRecordingEndsWithTheApplication()
    {
        string window = await StartDemoAsync("--registration", "Registration");
        using InspectorSession session = new(Screen, Worker, TimeSpan.FromSeconds(15));
        await session.StartRecordingAsync(new StartRecordingRequest(window, []), Token);
        (int x, int y) = await MiddleOfAsync(window, "Save", _address);
        Person.Minimize(HandleOf(window));
        await Task.Delay(500, Token);
        Person.Restore(HandleOf(window));
        await Task.Delay(500, Token);

        // The new dialog needs a snapshot, which waits here until the application is gone.
        using ManualResetEventSlim release = new();
        Task<bool> busy = OnWorkerAsync(() => release.Wait(TimeSpan.FromSeconds(30)));
        Person.Click(x, y);
        await UntilAsync(session, TestCommand.Click);
        await Task.Delay(500, Token);
        Application.Kill();
        await Application.WaitForExitAsync(Token);
        await Task.Delay(500, Token);
        release.Set();
        Assert.IsTrue(await busy);

        Assert.IsTrue(await OnWorkerAsync(() => true));
        Assert.AreEqual("Click Save", StepsOf(session.StopRecording()));
    }

    private static string StepsOf(RecordingState state) => string.Join(
        ", ", state.Steps.Select(step => step.Command == TestCommand.ShouldDisplay ? "ShouldDisplay" : $"{step.Command} {step.Selector.TrimStart('#')}"));

    /// <summary>A test that fails here says what the recorder has.</summary>
    private async Task UntilAsync(InspectorSession session, Func<RecordingState, bool> isReady)
    {
        for (int attempt = 0; session.ReadRecording() is var state && !isReady(state); attempt++)
        {
            Assert.IsLessThan(200, attempt, $"Steps: {StepsOf(state)}. Doubts: {string.Join(", ", state.Doubts)}.");
            await Task.Delay(50, Token);
        }
    }

    private Task UntilAsync(InspectorSession session, TestCommand command, int count = 1) =>
        UntilAsync(session, state => state.Steps.Count(step => step.Command == command) == count);
}
