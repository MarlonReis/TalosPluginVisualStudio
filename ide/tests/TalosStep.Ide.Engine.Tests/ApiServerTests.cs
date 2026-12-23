using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StreamJsonRpc;
using TalosStep.Ide.Host;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class ApiServerTests
{
    private readonly FakeParent parent = new();
    private readonly string pipeName = TestPipe.NewName();

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task InitializeReturnsVersionsAndDisconnectEndsServer()
    {
        Task<int> server = RunServer(TimeSpan.FromSeconds(20));
        using (JsonRpc client = await ConnectAsync())
        {
            InitializeResult result = await InitializeAsync(client, ProtocolInfo.Version);
            Assert.AreEqual("9.9.9", result.HostVersion);
        }

        Assert.AreEqual(ExitCodes.Success, await server);
    }

    [TestMethod]
    public async Task IncompatibleVersionReturnsClearError()
    {
        Task<int> server = RunServer(TimeSpan.FromSeconds(20));
        using (JsonRpc client = await ConnectAsync())
        {
            RemoteInvocationException exception = await Assert.ThrowsAsync<RemoteInvocationException>(
                () => InitializeAsync(client, ProtocolInfo.Version + ".1"));
            Assert.AreEqual(ProtocolErrorCodes.IncompatibleVersion, exception.ErrorCode);
            StringAssert.Contains(exception.Message, "protocol version");
        }

        await server;
    }

    [TestMethod]
    public async Task ParentExitEndsConnectedServer()
    {
        Task<int> server = RunServer(TimeSpan.FromSeconds(20));
        using JsonRpc client = await ConnectAsync();
        await InitializeAsync(client, ProtocolInfo.Version);

        parent.Exit();

        Assert.AreEqual(ExitCodes.Success, await server);
    }

    [TestMethod]
    public async Task ParentExitEndsWaitingServer()
    {
        Task<int> server = RunServer(TimeSpan.FromSeconds(20));

        parent.Exit();

        Assert.AreEqual(ExitCodes.NoClient, await server);
    }

    [TestMethod]
    public async Task MissingClientEndsServer() =>
        Assert.AreEqual(ExitCodes.NoClient, await RunServer(TimeSpan.FromMilliseconds(50)));

    [TestMethod]
    public async Task CancellationEndsWaitingServer()
    {
        using CancellationTokenSource source = new();
        Task<int> server = RunServer(TimeSpan.FromSeconds(20), source.Token);

        await source.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => server);
    }

    [TestMethod]
    public async Task CancellationEndsConnectedServer()
    {
        using CancellationTokenSource source = new();
        Task<int> server = RunServer(TimeSpan.FromSeconds(20), source.Token);
        using JsonRpc client = await ConnectAsync();
        await InitializeAsync(client, ProtocolInfo.Version);

        await source.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => server);
    }

    private static Task<InitializeResult> InitializeAsync(JsonRpc client, string version) =>
        client.InvokeAsync<InitializeResult>(
            ProtocolInfo.InitializeMethod,
            new InitializeRequest { ProtocolVersion = version, SolutionFolder = Path.GetTempPath() });

    private Task<int> RunServer(TimeSpan connectTimeout, CancellationToken cancellationToken = default) =>
        new ApiServer(new Handshake("9.9.9", "10.0.0"), parent, connectTimeout, TextWriter.Null)
            .RunAsync(pipeName, cancellationToken);

    private async Task<JsonRpc> ConnectAsync()
    {
        NamedPipeClientStream pipe = new(
            ".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(TestContext.CancellationToken);
        JsonRpc rpc = new(new HeaderDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter()));
        rpc.StartListening();
        return rpc;
    }

    private sealed class FakeParent : IParentProcess
    {
        private readonly TaskCompletionSource exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Exit() => exit.SetResult();

        public Task WaitForExitAsync(CancellationToken cancellationToken) => exit.Task.WaitAsync(cancellationToken);
    }
}
