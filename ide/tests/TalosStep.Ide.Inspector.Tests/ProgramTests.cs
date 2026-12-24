using System;
using System.Drawing;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StreamJsonRpc;
using TalosStep.Core;
using TalosStep.Ide.Host;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Inspector.Tests;

/// <summary>The program and the small rules that need no window.</summary>
[TestClass]
public sealed class ProgramTests
{
    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    [TestMethod]
    [DataRow]
    [DataRow(ProtocolInfo.LspMode)]
    public void OtherArgumentsAreRefused(params string[] arguments) => Assert.AreEqual(ExitCodes.InvalidArguments, Program.Main(arguments));

    [TestMethod]
    public async Task TheProgramServesItsPipe()
    {
        string name = "tt." + Guid.NewGuid().ToString("N");
        Task<int> program = Task.Run(() => Program.Main(
            [ProtocolInfo.ApiMode, ProtocolInfo.PipeOption, name, ProtocolInfo.ParentProcessOption, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)]));
        NamedPipeClientStream pipe = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(Token);
        using (JsonRpc client = new(new HeaderDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter())))
        {
            client.StartListening();
            InitializeResult result = await client.InvokeWithCancellationAsync<InitializeResult>(
                ProtocolInfo.InitializeMethod,
                [new InitializeRequest { ProtocolVersion = ProtocolInfo.Version, SolutionFolder = System.IO.Path.GetTempPath() }],
                Token);
            Assert.AreEqual(ProtocolInfo.Version, result.ProtocolVersion);
        }

        Assert.AreEqual(ExitCodes.Success, await program.WaitAsync(Token));
    }

    [TestMethod]
    [DataRow(true, null, true)]
    [DataRow(true, true, true)]
    [DataRow(false, false, true)]
    [DataRow(false, true, false)]
    [DataRow(false, null, false)]
    public void AnElevatedApplicationNeedsAnElevatedInspector(bool isElevated, bool? isOtherElevated, bool expected) =>
        Assert.AreEqual(expected, WindowsScreen.CanRead(isElevated, isOtherElevated));

    [TestMethod]
    public void AProcessThatEndedHasNoFacts()
    {
        Assert.IsNull(NativeMethods.IsElevated(-1));
        Assert.IsNotNull(NativeMethods.IsElevated(Environment.ProcessId));
        Assert.AreEqual(string.Empty, WindowsScreen.NameOf(-1));
        Assert.AreNotEqual(string.Empty, WindowsScreen.NameOf(Environment.ProcessId));
    }

    [TestMethod]
    public void AControlOutsideTheScreenHasNoArea()
    {
        Assert.AreEqual(Rectangle.Empty, ElementReader.AreaOf(System.Windows.Rect.Empty));
        Assert.AreEqual(Rectangle.FromLTRB(1, 2, 5, 7), ElementReader.AreaOf(new System.Windows.Rect(1.5, 2.5, 3, 4)));
    }

    [TestMethod]
    public void OnlyTheStartOfALongTextIsKept()
    {
        Assert.AreEqual(string.Empty, ElementReader.Shorten(null));
        Assert.AreEqual("name", ElementReader.Shorten("name"));
        Assert.AreEqual(new string('a', 200), ElementReader.Shorten(new string('a', 201)));
    }

    [TestMethod]
    public void OnlyMoreThanOneControlIsAmbiguous()
    {
        InvalidOperationException two = new() { Data = { ["Code"] = "AmbiguousElement" } };
        Assert.AreEqual("two", Answers.OrAmbiguous(() => throw two, "two"));
        Assert.AreEqual("one", Answers.OrAmbiguous(() => "one", "two"));
        Assert.ThrowsExactly<InvalidOperationException>(() => Answers.OrAmbiguous(() => throw new InvalidOperationException(), "two"));
    }

    [TestMethod]
    [DataRow(15, 15, "small")]
    [DataRow(1, 1, "large")]
    [DataRow(45, 45, "dialog")]
    [DataRow(90, 90, null)]
    public void TheButtonUnderThePointerIsTheOneInFront(int x, int y, string? expected) => Assert.AreEqual(expected, RecordingWatch.ButtonAt(
        [
            new("large", new Rectangle(0, 0, 50, 50), false), new("small", new Rectangle(10, 10, 10, 10), false), new("near", new Rectangle(44, 44, 3, 3), false),
            new("dialog", new Rectangle(40, 40, 20, 20), true),
        ],
        x,
        y));

    [TestMethod]
    public void OnlyTheEndOfAnApplicationIsExpected()
    {
        foreach (Exception exception in new Exception[]
        {
            new ElementNotAvailableException(), new COMException(), new InvalidOperationException(), new ArgumentException("gone"), new TimeoutException(),
            new InfrastructureException("gone"),
        })
        {
            Assert.AreEqual("gone", Answers.OrGone(() => throw exception, "gone"));
        }

        Assert.AreEqual("here", Answers.OrGone(() => "here", "gone"));
        Assert.ThrowsExactly<NotSupportedException>(() => Answers.OrGone(() => throw new NotSupportedException(), "gone"));
    }
}
