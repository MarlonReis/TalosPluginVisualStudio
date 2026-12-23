using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Inspection;
using TalosStep.Ide.Engine.Recorder;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>A snapshot of the "Registration" window of the demo, with a dialog.</summary>
[TestClass]
public sealed class ScreenRecorderTests
{
    private static readonly TimeSpan _now = TimeSpan.FromMilliseconds(100);

    private static readonly ScreenIndex _index = new(
    [
        Node("w", null, "Registration", "MainWindow"),
        Node("a", "w", "Address", "Address"),
        Node("c", "w", "Contact", "Contact"),
        Node("a1", "a", "Save", "", ControlPattern.Invoke),
        Node("a2", "a1", "Save", ""),
        Node("c1", "c", "Save", "", ControlPattern.Invoke),
        Node("c2", "c", "Mail", "Mail", ControlPattern.Value),
        Node("h", "c", "Hidden", "Hidden") with { Control = new ScreenControl { Id = "h", Name = "Hidden", Type = "Text", IsOffscreen = true } },
        Node("d", "w", "Confirmation", "ConfirmationDialog") with { IsDialog = true },
        Node("d1", "d", "Buttons", ""),
        Node("d2", "d1", "Yes", "", ControlPattern.Invoke),
        Node("x", "missing", "Lost", "Lost"),
        Node("l1", "l2", "Loop", ""),
        Node("l2", "l1", "Loop 2", ""),
        Node("w", null, "Twice", ""),
    ]);

    private readonly ScreenRecorder recorder = new([]);

    public static IEnumerable<object[]> Searches() =>
    [
        ["Save", "", SelectorStatus.Ambiguous, "a1,c1"],
        ["Save", "Address", SelectorStatus.Found, "a1"],
        ["Save", "Address/Contact", SelectorStatus.ScopeMissing, ""],
        ["Save", "Save", SelectorStatus.ScopeAmbiguous, "a1,c1"],
        ["#Mail", "#Contact", SelectorStatus.Found, "c2"],
        ["mail", "", SelectorStatus.Waiting, ""],
        ["Hidden", "", SelectorStatus.Waiting, ""],
        ["Registration", "", SelectorStatus.Waiting, ""],
        ["Yes", "!Confirmation", SelectorStatus.Found, "d2"],
        ["Yes", "!Address", SelectorStatus.ScopeMissing, ""],
        ["Lost", "", SelectorStatus.Found, "x"],
        ["Loop", "", SelectorStatus.Found, "l1"],
        ["", "", SelectorStatus.Waiting, ""],
        ["#", "", SelectorStatus.Waiting, ""],
    ];

    [TestMethod]
    [DynamicData(nameof(Searches))]
    public void ASnapshotFollowsTheRulesOfTheFramework(string selector, string scopes, SelectorStatus status, string found)
    {
        ScreenScope[] parts = [.. scopes.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(text => new ScreenScope(text.TrimStart('!'), text.StartsWith('!')))];

        SelectorResult result = _index.Find(selector, parts);

        Assert.AreEqual((status, found), (result.Status, string.Join(',', result.Matches.Select(control => control.Id))));
    }

    [TestMethod]
    public void AControlKnowsItsPanelsAndItsDialog()
    {
        ControlDetail save = _index.Read("a1")!;
        ControlDetail yes = _index.Read("d2")!;

        CollectionAssert.AreEqual(new[] { "Address" }, save.Ancestors.Select(item => item.Name).ToArray());
        Assert.IsNull(save.Dialog);
        CollectionAssert.AreEqual(new[] { "Buttons" }, yes.Ancestors.Select(item => item.Name).ToArray());
        Assert.AreEqual("Confirmation", yes.Dialog!.Name);
        Assert.IsNull(_index.Read("gone"));
    }

    [TestMethod]
    public void ARecordingUsesWhatWasKnownBeforeTheClick()
    {
        recorder.Learn(_index);
        recorder.Learn(new ScreenIndex([]));
        Assert.IsTrue(recorder.Knows("a1"));
        Assert.IsFalse(recorder.Knows("a"));
        recorder.Add(new ScreenEvent(TestCommand.Click, "a1", null, _now, true));
        recorder.Add(new ScreenEvent(TestCommand.Click, "d2", null, _now, true));
        recorder.Add(new ScreenEvent(TestCommand.Fill, "c2", "a@b", _now, true));

        RecordingState state = recorder.Read();

        CollectionAssert.AreEqual(
            new[] { "Click Save in Address", "Click Yes in Confirmation", "Fill #Mail in " },
            state.Steps.Select(step => $"{step.Command} {step.Selector} in {string.Join('/', step.Scopes.Select(scope => scope.Selector))}").ToArray());
        Assert.AreEqual("a@b", recorder.Include(3).Argument);
    }

    [TestMethod]
    public void OnlyWhatThePersonDidIsAStep()
    {
        recorder.Learn(_index);
        recorder.Add(new ScreenEvent(TestCommand.Click, "a1", null, TimeSpan.FromSeconds(2), true));
        recorder.Add(new ScreenEvent(TestCommand.Click, "d2", null, _now, false));
        recorder.Add(new ScreenEvent(TestCommand.Click, "unknown", null, _now, true));

        RecordingState state = recorder.Read();
        recorder.Add(new ScreenEvent(TestCommand.Click, "a1", null, TimeSpan.FromSeconds(1), true));
        Assert.AreEqual(1, recorder.Read().Steps.Count);

        Assert.AreEqual(0, state.Steps.Count);
        CollectionAssert.AreEqual(
            new[] { DoubtReason.NotByPerson, DoubtReason.NotByPerson, DoubtReason.Gone }, state.Doubts.Select(doubt => doubt.Reason).ToArray());
    }

    [TestMethod]
    public void NothingIsAddedAfterTheEnd()
    {
        recorder.Learn(_index);
        Assert.IsTrue(recorder.Read().IsActive);
        recorder.Stop();
        recorder.Add(new ScreenEvent(TestCommand.Click, "a1", null, _now, true));

        Assert.IsFalse(recorder.Read().IsActive);
        Assert.AreEqual(0, recorder.Read().Steps.Count);
    }

    private static ScreenNode Node(string id, string? parent, string name, string automationId, params ControlPattern[] patterns) =>
        new(new ScreenControl { Id = id, Name = name, AutomationId = automationId, Type = "Button" }, parent, patterns, false, false);
}
