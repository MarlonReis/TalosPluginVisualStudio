using System;
using System.Diagnostics;
using System.IO;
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
        Assert.IsTrue(HostOptions.TryParse(["api", "--pipe", "name", "--parent-pid", "42"], out HostOptions? options));

        Assert.AreEqual(new HostOptions(ProtocolInfo.ApiMode, "name", 42), options);
    }

    [TestMethod]
    public void TrustMustBeAskedFor()
    {
        Assert.IsTrue(HostOptions.TryParse(["lsp"], out HostOptions? options));
        Assert.IsTrue(HostOptions.TryParse(["lsp", "--trusted-folders", "/a;/b"], out HostOptions? trusted));

        Assert.AreEqual(string.Empty, options.TrustedFolders);
        Assert.AreEqual("/a;/b", trusted.TrustedFolders);
        Assert.IsFalse(HostOptions.TryParse(["lsp", "--trusted-folders"], out _));
        Assert.IsTrue(HostOptions.TryParse(["lsp", "--pipe", "name"], out options));
        Assert.IsTrue(HostOptions.TryParse(["lsp", "--trusted-folders", "/a", "--pipe", "name"], out trusted));
        Assert.AreEqual(new HostOptions("lsp", "name", 0), options);
        Assert.AreEqual(new HostOptions("lsp", "name", 0, "/a"), trusted);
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
