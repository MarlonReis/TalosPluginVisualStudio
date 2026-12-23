using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StreamJsonRpc;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Navigation;

namespace TalosStep.VisualStudio.Tests;

/// <summary>The messages about documents that are not saved, with a server inside the test.</summary>
[TestClass]
public sealed class SourceChannelTests
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(10);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task OnlyChangesAreSentUntilTheEnd()
    {
        string name = HostPipe.NewName();
        await using NamedPipeServerStream pipe = new(
            name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        OpenDocuments documents = new();
        using CancellationTokenSource stop = new();
        Task client = Task.Run(() => SourceChannelClient.RunAsync(name, documents, stop.Token), TestContext.CancellationToken);
        await pipe.WaitForConnectionAsync(TestContext.CancellationToken);
        Channel<IReadOnlyList<DocumentChange>> received = Channel.CreateUnbounded<IReadOnlyList<DocumentChange>>();
        using JsonRpc rpc = new(new HeaderDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter()));
        rpc.AddLocalRpcMethod(ProtocolInfo.ChangeDocumentsMethod, (ChangeDocumentsRequest request) => received.Writer.TryWrite(request.Changes));
        rpc.StartListening();
        await Task.Delay(100, TestContext.CancellationToken);

        documents.Open("/a.cs", "1");
        Assert.AreEqual("/a.cs", (await received.Reader.ReadAsync(TestContext.CancellationToken).AsTask().WaitAsync(_limit)).Single().Path);
        documents.Update("/b.cs", "2");
        Assert.AreEqual("/b.cs", (await received.Reader.ReadAsync(TestContext.CancellationToken).AsTask().WaitAsync(_limit)).Single().Path);

        await stop.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => client.WaitAsync(_limit));
    }
}
