using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StreamJsonRpc;
using TalosStep.Ide.Engine.Inspection;
using TalosStep.Ide.Engine.Recorder;
using TalosStep.Ide.Host;
using TalosStep.Ide.Host.Inspection;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Uses the real server and the JSON messages. Only the screen is a fake.</summary>
[TestClass]
public sealed class InspectorServerTests
{
    private readonly FakeScreen screen = new();
    private readonly CancellationTokenSource parent = new();
    private Task<int> server = null!;
    private JsonRpc client = null!;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public async Task InitializeAsync()
    {
        string name = TestPipe.NewName();
        server = new InspectorServer(
            new Handshake("1.0.0", "10.0.0"), screen, screen, screen, new Parent(parent.Token), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(1), TextWriter.Null)
            .RunAsync(name, TestContext.CancellationToken);
        NamedPipeClientStream pipe = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(TestContext.CancellationToken);
        client = new JsonRpc(new HeaderDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter()));
        client.StartListening();
        if (TestContext.TestName != nameof(TheHandshakeComesFirst))
        {
            await SendAsync<InitializeResult>(ProtocolInfo.InitializeMethod, new InitializeRequest { ProtocolVersion = ProtocolInfo.Version, SolutionFolder = Path.GetTempPath() });
        }
    }

    [TestCleanup]
    public async Task CleanupAsync()
    {
        client.Dispose();
        await server;
        parent.Dispose();
    }

    [TestMethod]
    public async Task TheHandshakeComesFirst() => Assert.AreEqual(
        ProtocolErrorCodes.NotInitialized, await CodeOfAsync(ProtocolInfo.ScreenWindowsMethod, new EmptyRequest()));

    [TestMethod]
    public async Task TheScreenCanBeRead()
    {
        ScreenWindowList windows = await SendAsync<ScreenWindowList>(ProtocolInfo.ScreenWindowsMethod, new EmptyRequest());
        ScreenChildrenResult children = await SendAsync<ScreenChildrenResult>(ProtocolInfo.ScreenChildrenMethod, new ScreenChildrenRequest("w", null));
        InspectionResult save = await SendAsync<InspectionResult>(ProtocolInfo.InspectMethod, new ScreenControlRequest("w", "a1"));
        InspectionResult gone = await SendAsync<InspectionResult>(ProtocolInfo.InspectMethod, new ScreenControlRequest("w", "gone"));
        PickResult picked = await SendAsync<PickResult>(ProtocolInfo.PickMethod, new ScreenWindowRequest("w"));
        PictureResult picture = await SendAsync<PictureResult>(ProtocolInfo.PictureMethod, new PictureRequest("w", "a1", ["Salary"]));
        FrameResult frame = await SendAsync<FrameResult>(ProtocolInfo.FrameMethod, new FrameRequest("/x.mp4", 7));
        DifferenceResult difference = await SendAsync<DifferenceResult>(ProtocolInfo.DifferenceMethod, new DifferenceRequest([1], [2]));
        Assert.IsTrue(await SendAsync<bool>(ProtocolInfo.HighlightMethod, new HighlightRequest("w", ["a1", "c1"])));

        Assert.AreEqual("Registration", windows.Windows.Single().Title);
        Assert.AreEqual("w", children.Controls.Single().Id);
        Assert.AreEqual(("Save", "Address"), (save.Suggestions[0].Selector, save.Suggestions[0].Scopes.Single().Selector));
        CollectionAssert.Contains(save.Commands.ToArray(), "Click");
        Assert.IsNull(gone.Detail);
        Assert.AreEqual("a1", picked.Control);
        Assert.AreEqual((2, 0.5), (difference.Png!.Single(), difference.ChangedShare));
        Assert.AreEqual((3, 7d), (frame.Png!.Single(), frame.DurationMs));
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, picture.Png);
        CollectionAssert.AreEqual(new[] { "a1", "c1" }, screen.Marked.ToArray());
    }

    /// <summary>Acceptance scenario @IDE-008, without the real window.</summary>
    [TestMethod]
    public async Task ASelectorTellsWhatTheFrameworkWouldDo()
    {
        SelectorResult save = await SendAsync<SelectorResult>(ProtocolInfo.TestSelectorMethod, new SelectorRequest("w", "Save", []));
        SelectorResult scoped = await SendAsync<SelectorResult>(ProtocolInfo.TestSelectorMethod, new SelectorRequest("w", "Save", [new ScreenScope("Address", false)]));
        SelectorResult blank = await SendAsync<SelectorResult>(ProtocolInfo.TestSelectorMethod, new SelectorRequest("w", " ", []));
        SelectorResult hash = await SendAsync<SelectorResult>(ProtocolInfo.TestSelectorMethod, new SelectorRequest("w", "Save", [new ScreenScope("#", false)]));

        Assert.AreEqual((SelectorStatus.Ambiguous, 2), (save.Status, save.Matches.Count));
        Assert.AreEqual(SelectorStatus.Found, scoped.Status);
        CollectionAssert.Contains(scoped.Warnings.ToArray(), SelectorWarning.HiddenInEvidence);
        Assert.AreEqual((SelectorStatus.Invalid, SelectorStatus.Invalid), (blank.Status, hash.Status));
    }

    [TestMethod]
    public async Task ARecordingStartsStopsAndGivesOneValue()
    {
        Assert.AreEqual(ProtocolErrorCodes.NoRecording, await CodeOfAsync(ProtocolInfo.ReadRecordingMethod, new EmptyRequest()));
        await SendAsync<RecordingState>(ProtocolInfo.StartRecordingMethod, new StartRecordingRequest("w", []));
        screen.Recorder!.Add(new ScreenEvent(TestCommand.Fill, "c2", "typed text", TimeSpan.Zero, true));
        RecordingState during = await SendAsync<RecordingState>(ProtocolInfo.ReadRecordingMethod, new EmptyRequest());
        RecordingState check = await SendAsync<RecordingState>(ProtocolInfo.AddCheckMethod, new AddCheckRequest("c2", TestCommand.ShouldHaveValue));
        RecordingState refused = await SendAsync<RecordingState>(ProtocolInfo.AddCheckMethod, new AddCheckRequest("a1", TestCommand.ShouldBeEnabled));
        RecordingState gone = await SendAsync<RecordingState>(ProtocolInfo.AddCheckMethod, new AddCheckRequest("gone", TestCommand.ShouldDisplay));
        RecordingState password = await SendAsync<RecordingState>(ProtocolInfo.AddCheckMethod, new AddCheckRequest("p", TestCommand.ShouldHaveValue));
        int notACheck = await CodeOfAsync(ProtocolInfo.AddCheckMethod, new AddCheckRequest("a1", TestCommand.Click));
        RecordingState after = await SendAsync<RecordingState>(ProtocolInfo.StopRecordingMethod, new EmptyRequest());
        RecordedStep value = await SendAsync<RecordedStep>(ProtocolInfo.IncludeValueMethod, new RecordedStepRequest(1));

        Assert.IsTrue(during.IsActive);
        Assert.IsNull(during.Steps.Single().Argument);
        Assert.IsTrue(check.HasCheck);
        Assert.AreEqual(DoubtReason.CheckNeedsScope, refused.Doubts.Single().Reason);
        Assert.AreEqual(DoubtReason.Gone, gone.Doubts.Single().Reason);
        Assert.IsTrue(password.Steps[^1].IsSecret);
        CollectionAssert.AreEqual(new[] { "c2" }, screen.ValuesRead.ToArray());
        Assert.AreEqual(ProtocolErrorCodes.NoRecording, notACheck);
        Assert.IsFalse(after.IsActive);
        Assert.AreEqual("typed text", value.Argument);
        Assert.IsTrue(screen.IsDisposed);
    }

    /// <summary>The screen can only be read, so neither the inspector nor the recorder can send input.</summary>
    [TestMethod]
    public void TheScreenHasNoMethodThatSendsInput() => CollectionAssert.AreEquivalent(
        new[] { "ListWindows", "ListChildren", "Read", "Find", "Highlight", "TakePicture", "ReadValue", "Record", "PickAsync" },
        typeof(IScreen).GetMethods().Select(method => method.Name).ToArray());

    [TestMethod]
    public async Task AFrozenApplicationEndsTheProcessWithAClearError()
    {
        screen.IsFrozen = true;

        Assert.AreEqual(ProtocolErrorCodes.ScreenStalled, await CodeOfAsync(ProtocolInfo.ScreenWindowsMethod, new EmptyRequest()));
        Assert.AreEqual(ExitCodes.Stalled, await server);
    }

    [TestMethod]
    public async Task TheParentEndsTheServer()
    {
        await parent.CancelAsync();

        Assert.AreEqual(ExitCodes.Success, await server);
    }

    private Task<T> SendAsync<T>(string method, object request) =>
        client.InvokeWithCancellationAsync<T>(method, [request], TestContext.CancellationToken);

    private async Task<int> CodeOfAsync(string method, object request) =>
        (await Assert.ThrowsAsync<RemoteInvocationException>(() => SendAsync<object>(method, request))).ErrorCode;

    private sealed class Parent(CancellationToken end) : IParentProcess
    {
        public async Task WaitForExitAsync(CancellationToken cancellationToken) =>
            await Task.Delay(Timeout.Infinite, end).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private sealed class FakeScreen : IScreen, IScreenWorker, IVideoReader, IDisposable
    {
        private readonly ScreenIndex index = new(
        [
            Node("w", null, "Registration", ControlPattern.Invoke),
            Node("a", "w", "Address", ControlPattern.Text),
            Node("c", "w", "Contact", ControlPattern.Text),
            Node("a1", "a", "Save", ControlPattern.Invoke),
            Node("c1", "c", "Save", ControlPattern.Invoke),
            Node("c2", "c", "Mail", ControlPattern.Value),
            Node("p", "c", "Password", ControlPattern.Value) with { Control = new ScreenControl { Id = "p", Name = "Password", Type = "Edit", IsPassword = true } },
        ]);

        public bool IsFrozen { get; set; }

        public bool IsDisposed { get; private set; }

        public ScreenRecorder? Recorder { get; private set; }

        public List<string> ValuesRead { get; } = [];

        public IReadOnlyList<string> Marked { get; private set; } = [];

        public Task<T> InvokeAsync<T>(Func<T> action, CancellationToken cancellationToken) =>
            IsFrozen ? new TaskCompletionSource<T>().Task : Task.Run(action, cancellationToken);

        public IReadOnlyList<ScreenWindow> ListWindows() => [new ScreenWindow("w", "Registration", "PayrollDemo", 1, true)];

        public ScreenChildrenResult ListChildren(string window, string? parent) => new([index.Nodes[0].Control], false, false);

        public ControlDetail? Read(string window, string control) => index.Read(control);

        public SelectorResult Find(string window, string selector, IReadOnlyList<ScreenScope> scopes) => index.Find(selector, scopes);

        public void Highlight(string window, IReadOnlyList<string> controls) => Marked = controls;

        public byte[]? TakePicture(PictureRequest request) => [1, 2];

        public Task<FrameResult> ReadAsync(FrameRequest request, CancellationToken cancellationToken) => Task.FromResult(new FrameResult([3], request.OffsetMs));

        public Task<DifferenceResult> CompareAsync(DifferenceRequest request, CancellationToken cancellationToken) => Task.FromResult(new DifferenceResult(request.Second, 0.5));

        public string? ReadValue(string window, string control)
        {
            ValuesRead.Add(control);
            return "value";
        }

        public IDisposable Record(string window, ScreenRecorder recorder)
        {
            recorder.Learn(index);
            Recorder = recorder;
            return this;
        }

        public Task<string?> PickAsync(string window, CancellationToken cancellationToken) => Task.FromResult<string?>("a1");

        public void Dispose() => IsDisposed = true;

        private static ScreenNode Node(string id, string? parent, string name, ControlPattern pattern) =>
            new(new ScreenControl { Id = id, Name = name, Type = "Button" }, parent, [pattern], false, false);
    }
}
