using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Editor;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class EditorTextTests
{
    [TestMethod]
    [DataRow("a\nbc", 1, 0, 2, 1, 0, 1, 2)]
    [DataRow("a\r\nbc", 1, 0, 2, 1, 0, 1, 2)]
    [DataRow("a\rbc", 1, 0, 2, 1, 0, 1, 2)]
    [DataRow("a\u2028bc", 1, 0, 2, 0, 2, 0, 4)]
    [DataRow("a\fb\nc", 2, 0, 1, 1, 0, 1, 1)]
    [DataRow("\uFEFFab", 0, 0, 1, 0, 1, 0, 2)]
    [DataRow("\uD83D\uDE00\u00E9 x", 0, 4, 5, 0, 4, 0, 5)]
    public void RangeUsesTheLinesOfTheEditor(
        string text, int line, int start, int end, int startLine, int startCharacter, int endLine, int endCharacter) =>
        Assert.AreEqual(
            new TextRange(new TextPosition(startLine, startCharacter), new TextPosition(endLine, endCharacter)),
            new EditorText(text).RangeOf(line, start, end));

    [TestMethod]
    [DataRow("a\nbc", 1, 1, 1, 1)]
    [DataRow("a\r\nbc", 0, 99, 0, 1)]
    [DataRow("a\r\nbc", 0, 2, 0, 1)]
    [DataRow("a\r\nbc", 1, int.MaxValue, 1, 2)]
    [DataRow("a\nbc", 9, 0, 1, 0)]
    [DataRow("a\nbc", -1, -5, 0, 0)]
    [DataRow("a\u2028bc", 0, 3, 1, 1)]
    [DataRow("a\n", 1, 0, 1, 0)]
    [DataRow("a\r", 1, 0, 1, 0)]
    [DataRow("a\n\rb", 2, 1, 2, 1)]
    [DataRow("", 0, 0, 0, 0)]
    [DataRow("\uFEFFab", 0, 0, 0, 0)]
    [DataRow("\uFEFFab", 0, 2, 0, 1)]
    public void PlaceOutsideALineMeansItsEnd(string text, int line, int character, int expectedLine, int expectedColumn) =>
        Assert.AreEqual((expectedLine, expectedColumn), new EditorText(text).Locate(new TextPosition(line, character)));
}
