using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class HandshakeTests
{
    private readonly Handshake handshake = new("1.2.3", "10.0.0");

    [TestMethod]
    public void AcceptReturnsVersions()
    {
        InitializeResult result = handshake.Accept(Request(ProtocolInfo.Version, Path.GetTempPath()));

        Assert.AreEqual(ProtocolInfo.Version, result.ProtocolVersion);
        Assert.AreEqual("1.2.3", result.HostVersion);
        Assert.AreEqual("10.0.0", result.RuntimeVersion);
    }

    [TestMethod]
    [DataRow("0.0.9")]
    [DataRow(ProtocolInfo.Version + ".1")]
    public void AcceptRejectsOtherVersions(string version)
    {
        HandshakeException exception = Assert.ThrowsExactly<HandshakeException>(
            () => handshake.Accept(Request(version, Path.GetTempPath())));

        Assert.AreEqual(ProtocolErrorCodes.IncompatibleVersion, exception.ErrorCode);
        StringAssert.Contains(exception.Message, $"version {version}");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("relative")]
    public void AcceptRejectsRelativeFolder(string folder) => AssertInvalidFolder(folder);

    [TestMethod]
    public void AcceptRejectsMissingFolder() =>
        AssertInvalidFolder(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));

    [TestMethod]
    public void AcceptRejectsNull() =>
        Assert.ThrowsExactly<ArgumentNullException>(() => handshake.Accept(null!));

    private static InitializeRequest Request(string version, string folder) =>
        new() { ProtocolVersion = version, SolutionFolder = folder };

    private void AssertInvalidFolder(string folder)
    {
        HandshakeException exception = Assert.ThrowsExactly<HandshakeException>(
            () => handshake.Accept(Request(ProtocolInfo.Version, folder)));
        Assert.AreEqual(ProtocolErrorCodes.InvalidSolutionFolder, exception.ErrorCode);
    }
}
