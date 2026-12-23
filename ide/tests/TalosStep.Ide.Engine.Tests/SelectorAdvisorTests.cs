using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Inspection;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class SelectorAdvisorTests
{
    private static readonly ScreenControl _address = Control("g1", "Address", "Address", "Group");
    private static readonly ScreenControl _contact = Control("g2", "Contact", "Contact", "Group");
    private static readonly ScreenControl _save = Control("b1", "Save", "");

    private readonly List<string> asked = [];

    /// <summary>Acceptance scenario @IDE-008, without the screen.</summary>
    [TestMethod]
    public void ARepeatedNameGetsTheNearestPanel()
    {
        FakeScreen screen = new((_save, [_address]), (Control("b2", "Save", ""), [_contact]));

        SelectorSuggestion[] found = Advise(screen, new ControlDetail { Control = _save, Ancestors = [_address] });

        Assert.AreEqual(SelectorStatus.Ambiguous, screen.Find("Save", []).Status);
        Assert.AreEqual(2, screen.Find("Save", []).Matches.Count);
        Assert.AreEqual("Save", found[0].Selector);
        CollectionAssert.AreEqual(new[] { new ScreenScope("Address", false) }, found[0].Scopes.ToArray());
        CollectionAssert.AreEqual(new[] { new ScreenScope("#Address", false) }, found[1].Scopes.ToArray());
        CollectionAssert.AreEqual(new[] { "Save", "Address>Save", "#Address>Save" }, asked);
    }

    [TestMethod]
    public void TheAutomationIdComesBeforeTheName()
    {
        ScreenControl control = Control("b1", "Save", "SaveAddress");

        SelectorSuggestion[] found = Advise(new FakeScreen((control, [])), new ControlDetail { Control = control });

        CollectionAssert.AreEqual(new[] { "#SaveAddress", "Save" }, found.Select(item => item.Selector).ToArray());
        Assert.AreEqual(0, found[0].Warnings.Count);
        CollectionAssert.AreEqual(new[] { SelectorWarning.DependsOnLanguage, SelectorWarning.HiddenInEvidence }, found[1].Warnings.ToArray());
    }

    [TestMethod]
    public void ADialogIsAlwaysPartOfTheSelector()
    {
        ScreenControl yes = Control("y", "Yes", "");
        ScreenControl dialog = Control("d", "Confirmation", "ConfirmationDialog", "Window");
        FakeScreen screen = new((yes, [dialog]));

        SelectorSuggestion[] found = Advise(screen, new ControlDetail { Control = yes, Dialog = dialog });

        Assert.HasCount(2, found);
        CollectionAssert.AreEqual(new[] { new ScreenScope("Confirmation", true) }, found[0].Scopes.ToArray());
    }

    [TestMethod]
    public void NothingIsSuggestedWithoutAUniqueSelector()
    {
        ScreenControl blank = Control("b", " ", "");
        ScreenControl hash = Control("h", "#1", "");
        FakeScreen screen = new((_save, []), (Control("b2", "Save", ""), []));

        Assert.HasCount(0, Advise(screen, new ControlDetail { Control = _save }));
        Assert.HasCount(0, Advise(screen, new ControlDetail { Control = blank }));
        Assert.HasCount(0, Advise(screen, new ControlDetail { Control = hash }));
        CollectionAssert.AreEqual(new[] { "Save" }, asked);
    }

    /// <summary>A selector that finds another control is no suggestion. The outer control of the same name is the same place.</summary>
    [TestMethod]
    public void TheMatchMustBeTheControlOrItsContainer()
    {
        ScreenControl label = Control("t", "Save", "", "Text");
        FakeScreen screen = new((_save, []));

        Assert.HasCount(0, Advise(screen, new ControlDetail { Control = label }));
        Assert.HasCount(0, Advise(screen, new ControlDetail { Control = label, Ancestors = [_address] }));
        SelectorSuggestion[] inside = Advise(screen, new ControlDetail { Control = label, Ancestors = [_address, _save] });
        Assert.AreEqual("Save", inside[0].Selector);
    }

    [TestMethod]
    public void TheNumberOfTestsHasALimit()
    {
        ScreenControl[] panels = [.. Enumerable.Range(0, 40).Select(number => Control("p" + number, "P" + number, "I" + number))];

        Advise(new FakeScreen(), new ControlDetail { Control = _save, Ancestors = panels });

        Assert.HasCount(24, asked);
        Assert.AreEqual("P39>Save", asked[1]);
    }

    [TestMethod]
    [DataRow("#Save", "")]
    [DataRow("#12345", "GeneratedId,HiddenInEvidence")]
    [DataRow("#ctl00_Name", "GeneratedId,HiddenInEvidence")]
    [DataRow("#button1234", "GeneratedId,HiddenInEvidence")]
    [DataRow("#a1b2c3d4-0000-4000-8000-000000000000", "GeneratedId,HiddenInEvidence")]
    [DataRow("#panel_deadbeef01", "GeneratedId,HiddenInEvidence")]
    [DataRow("#Line2", "HiddenInEvidence")]
    [DataRow("#Salary", "HiddenInEvidence")]
    [DataRow("Save", "DependsOnLanguage,HiddenInEvidence")]
    [DataRow("42", "HiddenInEvidence")]
    public void WarningsTellWhatCanGoWrong(string selector, string warnings) =>
        Assert.AreEqual(warnings, string.Join(',', SelectorAdvisor.WarningsOf(selector, ["Salary"])));

    [TestMethod]
    public void CommandsComeFromThePatterns()
    {
        ControlDetail text = new() { Control = _save, Patterns = [ControlPattern.Value] };
        ControlDetail list = new() { Control = _save, Patterns = [ControlPattern.Selection, ControlPattern.Scroll, ControlPattern.Invoke, ControlPattern.Toggle] };

        CollectionAssert.AreEqual(
            new[] { TestCommand.Fill, TestCommand.ShouldDisplay, TestCommand.ShouldNotDisplay, TestCommand.ShouldBeEnabled, TestCommand.ShouldHaveValue },
            CommandCatalog.For(text).ToArray());
        Assert.DoesNotContain(TestCommand.Fill, CommandCatalog.For(text with { IsReadOnly = true }));
        Assert.DoesNotContain(TestCommand.ShouldHaveValue, CommandCatalog.For(text with { Control = _save with { IsPassword = true } }));
        CollectionAssert.AreEqual(
            new[] { TestCommand.Click, TestCommand.Select, TestCommand.SetChecked, TestCommand.Scroll }, CommandCatalog.For(list).Take(4).ToArray());
    }

    private static ScreenControl Control(string id, string name, string automationId, string type = "Button") =>
        new() { Id = id, Name = name, AutomationId = automationId, Type = type };

    private SelectorSuggestion[] Advise(FakeScreen screen, ControlDetail detail) =>
        [.. SelectorAdvisor.Advise(detail, [], (selector, scopes) =>
        {
            asked.Add(string.Concat(scopes.Select(scope => scope.Selector + ">")) + selector);
            return screen.Find(selector, scopes);
        })];

    /// <summary>Each control with what contains it.</summary>
    private sealed class FakeScreen(params (ScreenControl Control, ScreenControl[] Parents)[] controls)
    {
        public SelectorResult Find(string selector, IReadOnlyList<ScreenScope> scopes)
        {
            ScreenControl[] found =
            [
                .. controls.Where(item => Matches(item.Control, selector) && scopes.All(scope => item.Parents.Any(parent => Matches(parent, scope.Selector))))
                    .Select(item => item.Control),
            ];
            return new SelectorResult(found.Length switch { 0 => SelectorStatus.Waiting, 1 => SelectorStatus.Found, _ => SelectorStatus.Ambiguous }, found);
        }

        private static bool Matches(ScreenControl control, string selector) =>
            selector.StartsWith('#') ? control.AutomationId == selector[1..] : control.Name == selector;
    }
}
