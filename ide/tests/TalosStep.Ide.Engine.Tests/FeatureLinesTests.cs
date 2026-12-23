using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Features;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>The lines are numbered from zero. A "/" in a text is the end of a line.</summary>
[TestClass]
public sealed class FeatureLinesTests
{
    [TestMethod]
    [DataRow("Given a/\"\"\"/x/\"\"\"/When b", "-DDD-")]
    [DataRow("Given a/\"\"\"/x/When b", "-DDD")]
    [DataRow("Given a/\"\"\"/x/\"\"\"", "-DDD")]
    [DataRow("\"\"\"/\"\"\"/When b", "DD-")]
    [DataRow("Given a/```/\"\"\"/```/When b", "-DDD-")]
    public void ADocStringEndsWithItsOwnFence(string text, string expected)
    {
        FeatureLines lines = Read(text);

        Assert.AreEqual(expected, string.Concat(Enumerable.Range(0, lines.Count).Select(index => lines.IsInDocString(index) ? 'D' : '-')));
    }

    [TestMethod]
    [DataRow("Scenario: a/Given x//@T/Scenario: b/Given y", 0, 2)]
    [DataRow("Scenario: a/Given x//@T/Scenario: b/Given y", 4, 6)]
    [DataRow("Scenario: a/Scenario: b", 0, 1)]
    [DataRow("Scenario: a//@T//Scenario: b", 0, 1)]
    [DataRow("Scenario: a/Given x//", 0, 2)]
    [DataRow("Scenario: a", 0, 1)]
    public void AScenarioEndsBeforeTheTagsOfTheNextOne(string text, int index, int end) => Assert.AreEqual(end, Read(text).EndOfScenario(index));

    [TestMethod]
    [DataRow("Scenario: a/Given x/@T/Scenario: b", 0, 2)]
    [DataRow("Scenario Outline: a/Given x/Examples:/| v |", 0, 2)]
    [DataRow("Scenario: a/Given x", 1, 2)]
    public void ABlockEndsAtTheNextTagsOrExamples(string text, int index, int end) => Assert.AreEqual(end, Read(text).EndOfBlock(index));

    [TestMethod]
    [DataRow("Scenario: a/Given x/Given y", 1, "Scenario: a//Given y", 1, 3)]
    [DataRow("Scenario: a/Given x/| a |/| b |/Given y", 2, "Scenario: a/Given x///Given y", 2, 5)]
    [DataRow("Scenario: a/Given x/| a |/| b |/| c |/Given y", 3, "Scenario: a/Given x/| a |//| c |/Given y", 3, 6)]
    [DataRow("| a |/| b |/Given y", 0, "//Given y", 0, 3)]
    [DataRow("Scenario: a/Given x/\"\"\"/t/\"\"\"/Given y", 2, "Scenario: a/Given x////Given y", 2, 6)]
    [DataRow("Scenario: a/Given x/\"\"\"/t/\"\"\"", 2, "Scenario: a/Given x///", 2, 5)]
    [DataRow("\"\"\"/\"\"\"/Given y", 0, "//Given y", 0, 3)]
    [DataRow("Scenario: a/Given x/@T/Scenario: b/Given y", 0, "//@T/Scenario: b/Given y", 0, 2)]
    [DataRow("Scenario Outline: a/Given x/Examples:/| v |/| 1 |/Scenario: b", 2, "Scenario Outline: a/Given x////Scenario: b", 2, 5)]
    [DataRow("@T/Scenario: a/Given x/Scenario: b", 0, "/Scenario: a/Given x/Scenario: b", 0, 3)]
    [DataRow("# language: xx/Feature: a/Scenario: b", 0, "/Feature: a/Scenario: b", 0, 3)]
    [DataRow("Feature: a/# language: xx/Scenario: b", 1, "Feature: a//Scenario: b", 1, 2)]
    [DataRow("Scenario: a/@T/", 2, "Scenario: a//", 1, 3)]
    [DataRow("@T//", 2, "//", 0, 3)]
    public void OnlyWhatTheParserRefusedIsRemoved(string text, int index, string expected, int start, int end)
    {
        FeatureLines lines = Read(text);

        Range? affected = lines.Remove(index);

        Assert.AreEqual(expected, lines.Text.Replace('\n', '/'));
        Assert.AreEqual(start..end, affected);
    }

    [TestMethod]
    [DataRow("//", 2)]
    [DataRow("Given x/", 1)]
    [DataRow("Scenario: a/@T/Given x/", 3)]
    public void AnEndWithoutTagsCannotBeRepaired(string text, int index)
    {
        FeatureLines lines = Read(text);

        Assert.IsNull(lines.Remove(index));
        Assert.AreEqual(text, lines.Text.Replace('\n', '/'));
    }

    private static FeatureLines Read(string text) => new(text.Replace('/', '\n'));
}
