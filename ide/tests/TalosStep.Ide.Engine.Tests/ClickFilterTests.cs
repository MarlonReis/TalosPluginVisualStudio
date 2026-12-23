using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Recorder;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class ClickFilterTests
{
    private readonly ClickFilter clicks = new();

    [TestMethod]
    [DataRow(false, false, 299, false, DisplayName = "A Windows Forms button also reports its new text")]
    [DataRow(false, false, 300, true, DisplayName = "A person clicked twice")]
    [DataRow(true, false, 299, false, DisplayName = "One click is invoked and reports the name")]
    [DataRow(false, true, 0, false, DisplayName = "One click reports the name and is invoked")]
    [DataRow(true, true, 0, true, DisplayName = "Each invocation is a click")]
    public void OneClickIsReportedOnce(bool isFirstInvoked, bool isSecondInvoked, int milliseconds, bool expected)
    {
        TimeSpan start = TimeSpan.FromDays(3);
        Assert.IsTrue(clicks.IsNew("1.2", isFirstInvoked, start));

        Assert.AreEqual(expected, clicks.IsNew("1.2", isSecondInvoked, start + TimeSpan.FromMilliseconds(milliseconds)));
    }

    [TestMethod]
    public void AnotherButtonIsAnotherClick()
    {
        Assert.IsTrue(clicks.IsNew("1.2", false, TimeSpan.Zero));
        Assert.IsTrue(clicks.IsNew("1.3", false, TimeSpan.Zero));
        Assert.IsTrue(clicks.IsNew("1.2", false, TimeSpan.Zero));
    }

    /// <summary>The time counts from the click, so a button that reports its name all the time does not hide the next clicks.</summary>
    [TestMethod]
    public void ARepeatedReportDoesNotExtendTheTime()
    {
        Assert.IsTrue(clicks.IsNew("1.2", false, TimeSpan.Zero));
        Assert.IsFalse(clicks.IsNew("1.2", false, TimeSpan.FromMilliseconds(200)));
        Assert.IsTrue(clicks.IsNew("1.2", false, TimeSpan.FromMilliseconds(400)));
    }
}
