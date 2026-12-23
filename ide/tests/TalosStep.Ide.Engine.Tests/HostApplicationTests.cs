using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Host;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class HostApplicationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow]
    [DataRow("other")]
    [DataRow("lsp", "extra")]
    [DataRow("lsp", "--trusted-folders", "/a", "extra")]
    [DataRow("lsp", "--other", "/a", "--pipe", "name")]
    [DataRow("lsp", "--other", "/a")]
    [DataRow("other", "--trusted-folders", "/a", "--pipe", "name")]
    [DataRow("lsp", "--pipe", "")]
    [DataRow("lsp", "--name", "name")]
    [DataRow("lsp", "--trusted-folders", "/a", "--pipe", "")]
    [DataRow("lsp", "--trusted-folders", "/a", "--name", "name")]
    [DataRow("lsp", "--other", "--pipe", "name")]
    [DataRow("api")]
    [DataRow("api", "--pipe", "", "--parent-pid", "1")]
    [DataRow("api", "--pipe", "name", "--parent-pid", "-1")]
    [DataRow("api", "--pipe", "name", "--parent-pid", "text")]
    [DataRow("api", "--name", "name", "--parent-pid", "1")]
    [DataRow("api", "--pipe", "name", "--parent", "1")]
    public async Task InvalidArgumentsShowUsage(params string[] args)
    {
        using StringWriter log = new();
        HostApplication application = new(Stream.Null, Stream.Null, log);

        int code = await application.RunAsync(args, TestContext.CancellationToken);

        Assert.AreEqual(ExitCodes.InvalidArguments, code);
        StringAssert.Contains(log.ToString(), "Usage:");
    }

    [TestMethod]
    public void ApiArgumentsAreRead()
    {
        Assert.AreEqual(new HostOptions(ProtocolInfo.ApiMode, "name", 42), HostOptions.Parse(["api", "--pipe", "name", "--parent-pid", "42"]));
    }

    [TestMethod]
    public void TrustMustBeAskedFor()
    {
        Assert.AreEqual(new HostOptions("lsp", string.Empty, 0), HostOptions.Parse(["lsp"]));
        Assert.AreEqual(new HostOptions("lsp", string.Empty, 0, "/a;/b"), HostOptions.Parse(["lsp", "--trusted-folders", "/a;/b"]));
        Assert.IsNull(HostOptions.Parse(["lsp", "--trusted-folders"]));
        Assert.AreEqual(new HostOptions("lsp", "name", 0), HostOptions.Parse(["lsp", "--pipe", "name"]));
        Assert.AreEqual(new HostOptions("lsp", "name", 0, "/a"), HostOptions.Parse(["lsp", "--trusted-folders", "/a", "--pipe", "name"]));
    }

    [TestMethod]
    public async Task LspModeEndsWhenInputCloses()
    {
        HostApplication application = new(Stream.Null, Stream.Null, TextWriter.Null);

        Assert.AreEqual(ExitCodes.Success, await application.RunAsync(["lsp"], TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task ApiModeEndsWhenParentDoesNotExist()
    {
        HostApplication application = new(Stream.Null, Stream.Null, TextWriter.Null);
        string[] args = ["api", "--pipe", TestPipe.NewName(), "--parent-pid", int.MaxValue.ToString()];

        Assert.AreEqual(ExitCodes.NoClient, await application.RunAsync(args, TestContext.CancellationToken));
    }

    /// <summary>Visual Studio connects a moment after it started the process.</summary>
    [TestMethod]
    public async Task ApiModeWaitsForTheClient()
    {
        HostApplication application = new(Stream.Null, Stream.Null, TextWriter.Null);
        string name = TestPipe.NewName();
        Task<int> running = application.RunAsync(["api", "--pipe", name, "--parent-pid", Environment.ProcessId.ToString()], TestContext.CancellationToken);

        await Task.Delay(300, TestContext.CancellationToken);
        Assert.IsFalse(running.IsCompleted);
        await using (NamedPipeClientStream client = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await client.ConnectAsync(TestContext.CancellationToken);
        }

        Assert.AreEqual(ExitCodes.Success, await running.WaitAsync(TimeSpan.FromSeconds(20), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task MainReportsInvalidArguments() =>
        Assert.AreEqual(ExitCodes.InvalidArguments, await Program.Main([]));

    [TestMethod]
    public async Task ParentProcessWaitCanBeCanceled()
    {
        using CancellationTokenSource source = new();
        Task wait = new ParentProcess(Environment.ProcessId).WaitForExitAsync(source.Token);
        Assert.IsFalse(wait.IsCompleted);

        await source.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => wait);
    }

    [TestMethod]
    public async Task ParentProcessWaitEndsWithTheProcess()
    {
        // The LSP mode waits for input, so it works as a parent that ends only when the test says so.
        ProcessStartInfo start = new("dotnet") { RedirectStandardInput = true };
        start.ArgumentList.Add(typeof(HostApplication).Assembly.Location);
        start.ArgumentList.Add(ProtocolInfo.LspMode);
        using Process process = Process.Start(start)!;
        Task wait = new ParentProcess(process.Id).WaitForExitAsync(TestContext.CancellationToken);
        Assert.IsFalse(wait.IsCompleted);

        process.Kill();

        await wait.WaitAsync(TimeSpan.FromSeconds(20), TestContext.CancellationToken);
    }
}
