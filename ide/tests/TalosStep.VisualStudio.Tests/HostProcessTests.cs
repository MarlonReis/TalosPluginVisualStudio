using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Navigation;

namespace TalosStep.VisualStudio.Tests;

/// <summary>Tests with the real helper process.</summary>
[TestClass]
public sealed class HostProcessTests
{
    private readonly FakeLog log = new();

    internal static string HostAssembly { get; } = Metadata("HostAssembly");

    [TestMethod]
    public async Task ExtensionAndHostExchangeVersions()
    {
        await using ProcessHostSession session = await LaunchAsync();

        InitializeResult result = await session.InitializeAsync(Request(ProtocolInfo.Version), CancellationToken.None);

        Assert.AreEqual(ProtocolInfo.Version, result.ProtocolVersion);
        Assert.AreEqual("0.1.1", result.HostVersion);
        StringAssert.StartsWith(result.RuntimeVersion, "10.");
        Assert.IsTrue(session.IsAlive);

        // The helper talks through its pipe, and no window appears.
        ProcessStartInfo start = ((Process)typeof(ProcessHostSession).GetField("process", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!).StartInfo;
        Assert.AreEqual((true, false, false), (start.CreateNoWindow, start.RedirectStandardInput, start.RedirectStandardOutput));
    }

    [TestMethod]
    public async Task AHelperThatDoesNotEndIsEnded()
    {
        Process slow = StartIdleHost();
        using Process watched = Process.GetProcessById(slow.Id);

        Assert.IsFalse(await ProcessHostSession.WaitAsync(watched, TimeSpan.Zero));
        await ProcessHostSession.EndAsync(slow, TimeSpan.Zero);

        Assert.IsTrue(watched.HasExited);
        Assert.IsTrue(await ProcessHostSession.WaitAsync(watched, TimeSpan.FromSeconds(10)));
    }

    /// <summary>A helper that never had a run has nothing to clean up, so nothing stays after the session.</summary>
    [TestMethod]
    [OSCondition(ConditionMode.Exclude, OperatingSystems.Windows)]
    public async Task AHelperWithoutRunsEndsWithTheSession()
    {
        System.IO.Pipelines.Pipe pipe = new();
        Process stuck = Process.Start("/bin/sleep", "30");
        using Process watched = Process.GetProcessById(stuck.Id);

        await new ProcessHostSession(stuck, new Duplex(pipe.Reader.AsStream())).DisposeAsync();

        Assert.IsTrue(watched.HasExited);
    }

    /// <summary>A helper that is saving or cleaning up needs a moment after its pipe closed.</summary>
    [TestMethod]
    [OSCondition(ConditionMode.Exclude, OperatingSystems.Windows)]
    public async Task TheHelperHasTimeToEndByItself()
    {
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        ProcessStartInfo start = new("/bin/sh");
        foreach (string argument in new[] { "-c", "sleep 0.3; : > \"$0\"", file })
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            System.IO.Pipelines.Pipe pipe = new();
            await new ProcessHostSession(Process.Start(start)!, new Duplex(pipe.Reader.AsStream())).DisposeAsync();

            Assert.IsTrue(File.Exists(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>The connection can stay open for a moment after the process ended.</summary>
    [TestMethod]
    public async Task AnEndedProcessIsNotAlive()
    {
        System.IO.Pipelines.Pipe pipe = new();
        Process ended = StartIdleHost();
        ended.Kill();
        await ended.WaitForExitAsync();
        await using ProcessHostSession session = new(ended, new Duplex(pipe.Reader.AsStream()));

        Assert.IsFalse(session.IsAlive);
    }

    [TestMethod]
    public async Task IncompatibleVersionIsReported()
    {
        await using ProcessHostSession session = await LaunchAsync();

        HostUnavailableException exception = await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => session.InitializeAsync(Request(ProtocolInfo.Version + ".1"), CancellationToken.None));

        Assert.AreEqual(HostFailure.IncompatibleProtocol, exception.Failure);
        StringAssert.Contains(exception.Message, "protocol version");
    }

    [TestMethod]
    public async Task InvalidFolderIsRejected()
    {
        await using ProcessHostSession session = await LaunchAsync();
        InitializeRequest request = new() { ProtocolVersion = ProtocolInfo.Version, SolutionFolder = "relative" };

        HostUnavailableException exception = await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => session.InitializeAsync(request, CancellationToken.None));

        Assert.AreEqual(HostFailure.Rejected, exception.Failure);
    }

    [TestMethod]
    public async Task StopEndsOnlyTheProcessThatTheExtensionStarted()
    {
        using Process other = StartIdleHost();
        await using ProcessHostSession session = await LaunchAsync();
        using Process started = Process.GetProcessById(session.ProcessId);

        await session.DisposeAsync();

        Assert.IsTrue(started.HasExited);
        Assert.IsFalse(other.HasExited);
        other.Kill();
    }

    [TestMethod]
    public async Task CrashIsRepairedByTheNextRequest()
    {
        ProcessHostSession? session = null;
        ProcessHostLauncher real = Launcher(HostAssembly);
        FakeLauncher launcher = new(async (_, token) => session = (ProcessHostSession)await real.LaunchAsync(token));
        await using HostConnection connection = new(launcher, new RestartBudget(TimeProvider.System), new OpenDocuments(), log);
        await connection.ConnectAsync(Path.GetTempPath(), CancellationToken.None);

        using (Process host = Process.GetProcessById(session!.ProcessId))
        {
            host.Kill();
            await host.WaitForExitAsync();
        }

        await connection.ConnectAsync(Path.GetTempPath(), CancellationToken.None);

        Assert.IsTrue(log.Messages.Any(message => message.Contains("ended unexpectedly")));
        Assert.AreEqual(2, log.Messages.Count(message => message.EndsWith("is running.")));
    }

    [TestMethod]
    public async Task CrashBeforeTheAnswerIsReported()
    {
        await using ProcessHostSession session = await LaunchAsync();
        using (Process host = Process.GetProcessById(session.ProcessId))
        {
            host.Kill();
            await host.WaitForExitAsync();
        }

        await Assert.ThrowsExactlyAsync<HostStartException>(
            () => session.InitializeAsync(Request(ProtocolInfo.Version), CancellationToken.None));
        await Assert.ThrowsExactlyAsync<HostStartException>(
            () => session.InvokeAsync<bool>(ProtocolInfo.ListUsagesMethod, new FileRequest { Path = "/a.cs" }, CancellationToken.None));
    }

    /// <summary>A helper that ends a run can need more time. The extension does not wait for it and does not end it.</summary>
    [TestMethod]
    public async Task AHelperThatCleansUpIsNotEnded()
    {
        string name = "tt." + Guid.NewGuid().ToString("N");
        await using System.IO.Pipes.NamedPipeServerStream server = new(
            name, System.IO.Pipes.PipeDirection.InOut, 1, System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
        System.IO.Pipes.NamedPipeClientStream client = new(".", name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync());
        Process slow = StartIdleHost();
        using Process watched = Process.GetProcessById(slow.Id);
        ProcessHostSession session = new(slow, client);
        using CancellationTokenSource source = new();
        Task run = session.InvokeAsync<bool>(ProtocolInfo.StartRunMethod, new RunRequest(), source.Token);

        await session.DisposeAsync();
        await session.DisposeAsync();

        await Assert.ThrowsAsync<Exception>(() => run);
        Assert.IsFalse(watched.HasExited);
        watched.Kill();
        await watched.WaitForExitAsync();
    }

    [TestMethod]
    public async Task HostEndsWhenItsParentEnds()
    {
        using Process parent = StartIdleHost();
        string pipe = "tt." + Guid.NewGuid().ToString("N");
        using Process host = StartHost("api", "--pipe", pipe, "--parent-pid", parent.Id.ToString());
        using System.IO.Pipes.NamedPipeClientStream client = new(
            ".", pipe, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await client.ConnectAsync(20_000);
        Assert.IsFalse(host.HasExited);

        parent.Kill();
        await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Assert.AreEqual(0, host.ExitCode);
    }

    [TestMethod]
    public async Task MissingRuntimeIsReported()
    {
        FakeDotnet[] computers = [new(null, null), new("/dotnet", "Microsoft.NETCore.App 8.0.0 [/x]")];
        foreach (FakeDotnet dotnet in computers)
        {
            ProcessHostLauncher launcher = new(new HostProgram(dotnet, HostAssembly, log), TimeSpan.FromSeconds(5));

            HostUnavailableException exception = await Assert.ThrowsExactlyAsync<HostUnavailableException>(
                () => launcher.LaunchAsync(CancellationToken.None));

            Assert.AreEqual(HostFailure.RuntimeMissing, exception.Failure);
        }
    }

    [TestMethod]
    public async Task MissingFilesAreReported() =>
        await Assert.ThrowsExactlyAsync<HostStartException>(
            () => Launcher(HostAssembly + ".missing").LaunchAsync(CancellationToken.None));

    [TestMethod]
    public async Task ProcessThatEndsAtStartIsReported()
    {
        string broken = Path.GetTempFileName();
        try
        {
            HostStartException exception = await Assert.ThrowsExactlyAsync<HostStartException>(
                () => Launcher(broken).LaunchAsync(CancellationToken.None));
            StringAssert.Contains(exception.Message, "ended with code");
        }
        finally
        {
            File.Delete(broken);
        }
    }

    [TestMethod]
    public async Task SlowStartIsReported()
    {
        ProcessHostLauncher launcher = new(new HostProgram(DotnetCommand.Installed(), HostAssembly, log), TimeSpan.FromMilliseconds(1));

        HostStartException exception = await Assert.ThrowsExactlyAsync<HostStartException>(
            () => launcher.LaunchAsync(CancellationToken.None));

        StringAssert.Contains(exception.Message, "in time");
    }

    [TestMethod]
    public async Task StartCanBeCanceled()
    {
        using CancellationTokenSource source = new();
        await source.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Launcher(HostAssembly).LaunchAsync(source.Token));

        // The runtime is known at once, so the process already starts. It needs more time than this to open its pipe.
        FakeDotnet dotnet = new(DotnetCommand.Installed().Path, "Microsoft.NETCore.App 10.0.0 [/x]");
        ProcessHostLauncher launcher = new(new HostProgram(dotnet, HostAssembly, log), TimeSpan.FromSeconds(20));
        using CancellationTokenSource later = new(TimeSpan.FromMilliseconds(20));
        await Assert.ThrowsAsync<OperationCanceledException>(() => launcher.LaunchAsync(later.Token));
    }

    /// <summary>A connection that says nothing.</summary>
    private sealed class Duplex(Stream input) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => input.ReadAsync(buffer, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
        }
    }

    internal static string Metadata(string key) => typeof(HostProcessTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == key).Value!;

    private static InitializeRequest Request(string version) =>
        new() { ProtocolVersion = version, SolutionFolder = Path.GetTempPath() };

    private static Process StartIdleHost() => StartHost("lsp");

    private static Process StartHost(params string[] arguments)
    {
        ProcessStartInfo start = new(DotnetCommand.Installed().Path!) { RedirectStandardInput = true };
        start.ArgumentList.Add(HostAssembly);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start)!;
    }

    private ProcessHostLauncher Launcher(string assembly) =>
        new(new HostProgram(DotnetCommand.Installed(), assembly, log), TimeSpan.FromSeconds(20));

    private async Task<ProcessHostSession> LaunchAsync() =>
        (ProcessHostSession)await Launcher(HostAssembly).LaunchAsync(CancellationToken.None);
}
