using System;
using System.Linq;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Recorder;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class RecordingBuilderTests
{
    private static readonly ScreenControl _page = Control("page", "Page");
    private readonly RecordingBuilder builder = new();

    [TestMethod]
    public void TypingBecomesOneFillWithTheFinalValueKeptBack()
    {
        foreach (string text in new[] { "A", "An", "Ana" })
        {
            builder.Add(Action(TestCommand.Fill, "Name", text));
        }

        builder.Add(Action(TestCommand.Click, "Save"));
        builder.Add(Action(TestCommand.Click, "Save"));
        RecordingState state = builder.Read(true);

        CollectionAssert.AreEqual(new[] { TestCommand.Fill, TestCommand.Click, TestCommand.Click }, state.Steps.Select(step => step.Command).ToArray());
        Assert.AreEqual((1, true, null), (state.Steps[0].Number, state.Steps[0].NeedsValue, state.Steps[0].Argument));
        Assert.DoesNotContain("Ana", JsonSerializer.Serialize(state));
        RecordedStep included = builder.Include(1);
        Assert.AreEqual(("Ana", false), (included.Argument, included.NeedsValue));
        Assert.IsTrue(state.IsActive);
        Assert.IsFalse(state.HasCheck);
    }

    [TestMethod]
    public void OnlyTheLastSelectionAndTheLastStateCount()
    {
        builder.Add(Action(TestCommand.Select, "Country", "Brazil"));
        builder.Add(Action(TestCommand.Select, "Country", "Chile"));
        builder.Add(Action(TestCommand.SetChecked, "Terms", "true"));
        builder.Add(Action(TestCommand.SetChecked, "Terms", "false"));
        builder.Add(Action(TestCommand.SetChecked, "News", "true"));

        CollectionAssert.AreEqual(new[] { "Chile", "false", "true" }, builder.Read(false).Steps.Select(step => step.Argument).ToArray());
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, builder.Read(false).Steps.Select(step => step.Number).ToArray());
    }

    [TestMethod]
    public void APasswordIsNeverKept()
    {
        const string Secret = "S3cret-Value";
        ScreenAction action = Action(TestCommand.Fill, "Password", Secret);
        builder.Add(action with { Control = action.Control! with { Control = action.Control.Control with { IsPassword = true } } });

        RecordedStep step = builder.Read(true).Steps.Single();
        EngineException exception = Assert.ThrowsExactly<EngineException>(() => builder.Include(1));

        Assert.IsTrue(step is { IsSecret: true, NeedsValue: true, Argument: null });
        Assert.AreEqual(ProtocolErrorCodes.SecretValue, exception.ErrorCode);
        Assert.DoesNotContain(Secret, JsonSerializer.Serialize(builder.Read(true)) + exception);
        object steps = typeof(RecordingBuilder).GetField("steps", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(builder)!;
        Assert.DoesNotContain(Secret, string.Join('|', ((System.Collections.IEnumerable)steps).Cast<object>()));
    }

    [TestMethod]
    public void WhatNobodyDidIsADoubt()
    {
        builder.Add(Action(TestCommand.Fill, "Total", "10") with { IsByPerson = false });
        builder.Add(Action(TestCommand.Fill, "Total", "11") with { IsByPerson = false });
        builder.Add(Action(TestCommand.Click, "Save") with { Suggestion = null });
        builder.Add(new ScreenAction(TestCommand.Click, null, null) { IsByPerson = true });
        builder.Add(new ScreenAction(TestCommand.Click, new ControlDetail { Control = Control("i", "", "Id") }, null) { IsByPerson = true });
        builder.Add(new ScreenAction(TestCommand.Click, new ControlDetail { Control = Control("j", "", "") }, null) { IsByPerson = true });

        RecordingState state = builder.Read(true);

        Assert.AreEqual(0, state.Steps.Count);
        CollectionAssert.AreEqual(
            new[]
            {
                new RecordingDoubt(TestCommand.Fill, "Total", DoubtReason.NotByPerson),
                new RecordingDoubt(TestCommand.Click, "Save", DoubtReason.NoSelector),
                new RecordingDoubt(TestCommand.Click, "", DoubtReason.Gone),
                new RecordingDoubt(TestCommand.Click, "#Id", DoubtReason.NoSelector),
                new RecordingDoubt(TestCommand.Click, "Button", DoubtReason.NoSelector),
            },
            state.Doubts.ToArray());
    }

    [TestMethod]
    public void AScrollOnlyStaysWhenTheNextControlIsInside()
    {
        builder.Add(Scroll("40"));
        builder.Add(Action(TestCommand.Click, "Outside"));
        builder.Add(Scroll("50"));
        builder.Add(Scroll("80"));
        builder.Add(Scroll("90") with { IsByPerson = false });
        builder.Add(Action(TestCommand.Click, "Inside", null, _page));
        builder.Add(Action(TestCommand.Click, "Again", null, _page));
        builder.Add(Scroll("10") with { Suggestion = null });
        builder.Add(Action(TestCommand.Click, "Last", null, _page));

        RecordingState state = builder.Read(true);

        CollectionAssert.AreEqual(
            new[] { "Click Outside ", "Scroll Page 80", "Click Inside ", "Click Again ", "Click Last " },
            state.Steps.Select(step => $"{step.Command} {step.Selector} {step.Argument}").ToArray());
        Assert.AreEqual(DoubtReason.NoSelector, state.Doubts.Single().Reason);
    }

    [TestMethod]
    [DataRow("A", "Id", "A")]
    [DataRow("", "I", "#I")]
    [DataRow("", "", "Button")]
    public void ADoubtNamesTheControlAsShortAsPossible(string name, string automationId, string expected)
    {
        builder.Add(Action(TestCommand.Click, name) with { Suggestion = null, Control = new ControlDetail { Control = Control("1", name, automationId) } });

        Assert.AreEqual(expected, builder.Read(true).Doubts.Single().Control);
    }

    [TestMethod]
    public void AScrollOfAnUnknownControlIsIgnored()
    {
        builder.Add(new ScreenAction(TestCommand.Scroll, null, null) { IsByPerson = true });
        builder.Add(Action(TestCommand.Click, "Save", null, _page));

        Assert.HasCount(1, builder.Read(true).Steps);
    }

    [TestMethod]
    public void ACheckCannotHaveAScope()
    {
        ScreenAction check = Action(TestCommand.ShouldHaveValue, "Total", "10") with { IsByPerson = false };
        SelectorSuggestion scoped = new("Save", [new ScreenScope("Address", false)], []);

        Assert.IsNull(builder.AddCheck(check));
        Assert.AreEqual(DoubtReason.CheckNeedsScope, builder.AddCheck(check with { Suggestion = scoped }));
        Assert.AreEqual(DoubtReason.NoSelector, builder.AddCheck(check with { Suggestion = null }));
        Assert.AreEqual(DoubtReason.Gone, builder.AddCheck(check with { Control = null }));
        Assert.IsTrue(builder.Read(false).HasCheck);
        Assert.IsTrue(builder.Read(false).Steps.Single().NeedsValue);
        Assert.AreEqual("10", builder.Include(1).Argument);
    }

    [TestMethod]
    public void OnlyATextCanBeIncluded()
    {
        builder.Add(Action(TestCommand.Click, "Save"));

        Assert.AreEqual(ProtocolErrorCodes.NoRecording, Assert.ThrowsExactly<EngineException>(() => builder.Include(1)).ErrorCode);
        Assert.AreEqual(ProtocolErrorCodes.NoRecording, Assert.ThrowsExactly<EngineException>(() => builder.Include(9)).ErrorCode);
    }

    [TestMethod]
    public void ARecordingHasALimit()
    {
        for (int number = 0; number < 1100; number++)
        {
            builder.Add(Action(TestCommand.Click, "B" + number));
            builder.Add(Action(TestCommand.Click, "C" + number) with { IsByPerson = false });
        }

        Assert.HasCount(1000, builder.Read(true).Steps);
        Assert.HasCount(1000, builder.Read(true).Doubts);
    }

    [TestMethod]
    [DataRow(-1, "0")]
    [DataRow(49.6, "50")]
    [DataRow(101, "100")]
    public void APercentageIsAWholeNumber(double percent, string text) => Assert.AreEqual(text, RecordingBuilder.PercentOf(percent));

    private static ScreenControl Control(string id, string name, string automationId = "") =>
        new() { Id = id, Name = name, AutomationId = automationId, Type = "Button" };

    private static ScreenAction Scroll(string percent) => Action(TestCommand.Scroll, "Page", percent) with { Control = new ControlDetail { Control = _page } };

    private static ScreenAction Action(TestCommand command, string name, string? argument = null, params ScreenControl[] parents) =>
        new(command, new ControlDetail { Control = Control(name, name), Ancestors = parents }, new SelectorSuggestion(name, [], []))
        {
            Argument = argument,
            IsByPerson = true,
        };
}
