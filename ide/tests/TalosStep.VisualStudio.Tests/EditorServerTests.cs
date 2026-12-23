using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Navigation;

namespace TalosStep.VisualStudio.Tests;

/// <summary>Tests the connection of the editor with the real language server.</summary>
[TestClass]
public sealed class EditorServerTests
{
    private const string Initialize = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"capabilities":{}}}""";

    private readonly FakeLog log = new();
    private readonly OpenDocuments documents = new();
    private readonly TaskCompletionSource<string> failure = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int failures;

    [TestMethod]
    [DataRow("")]
    [DataRow("/a b;/c")]
    public async Task ServerAnswersOverTheConnection(string trustedFolders)
    {
        await using EditorServer server = Create(HostProcessTests.HostAssembly);

        IDuplexPipe connection = (await server.StartAsync(new EditorOptions(true, trustedFolders), CancellationToken.None))!;
        string answer = await AskAsync(connection, Initialize);

        StringAssert.Contains(answer, "completionProvider");
    }

    /// <summary>The server changes its answer when a C# file that is not saved defines the step.</summary>
    [TestMethod]
    public async Task UnsavedSourcesReachTheServer()
    {
        using NavigationTests.Solution solution = new();
        string source = File.ReadAllText(solution.Steps);
        documents.Open(solution.Steps, source.Replace("\"ready\"", "\"other\""));
        await using EditorServer server = Create(HostProcessTests.HostAssembly);
        IDuplexPipe connection = (await server.StartAsync(EditorOptions.Default, CancellationToken.None))!;
        await AskAsync(connection, Initialize);
        await SendAsync(connection, """{"jsonrpc":"2.0","method":"initialized","params":{}}""");
        string uri = new Uri(solution.Feature).AbsoluteUri;
        string text = System.Text.Json.JsonSerializer.Serialize(File.ReadAllText(solution.Feature));
        await SendAsync(connection, """{"jsonrpc":"2.0","method":"textDocument/didOpen","params":{"textDocument":{"uri":"URI","languageId":"g","version":1,"text":TEXT}}}"""
            .Replace("URI", uri).Replace("TEXT", text));

        await WaitForAsync(connection, "TSG003");
        documents.Update(solution.Steps, source);
        await WaitForAsync(connection, "\"diagnostics\":[]");
        await server.StopAsync();

        Assert.IsFalse(log.Messages.Any(line => line.Contains("not available")), string.Join('\n', log.Messages));
    }

    /// <summary>The server refuses a relative path. The editor stays, with the files on disk.</summary>
    [TestMethod]
    public async Task ARefusedSourceDoesNotStopTheServer()
    {
        documents.Open("relative.cs", "class A { }");
        await using EditorServer server = Create(HostProcessTests.HostAssembly);
        IDuplexPipe connection = (await server.StartAsync(EditorOptions.Default, CancellationToken.None))!;
        for (int attempt = 0; !log.Messages.Any(line => line.Contains("not available to the editor")); attempt++)
        {
            Assert.IsLessThan(2000, attempt);
            await Task.Delay(10);
        }

        StringAssert.Contains(await AskAsync(connection, Initialize), "completionProvider");
        Assert.AreEqual(0, failures);
    }

    [TestMethod]
    public async Task EditorThatIsOffStartsNothing()
    {
        await using EditorServer server = Create(HostProcessTests.HostAssembly);

        Assert.IsNull(await server.StartAsync(new EditorOptions(false, string.Empty), CancellationToken.None));
        Assert.AreEqual(0, failures);
    }

    [TestMethod]
    public async Task StopIsNotAFailure()
    {
        await using EditorServer server = Create(HostProcessTests.HostAssembly);
        IDuplexPipe first = (await server.StartAsync(EditorOptions.Default, CancellationToken.None))!;
        await AskAsync(first, Initialize);

        IDuplexPipe second = (await server.StartAsync(EditorOptions.Default, CancellationToken.None))!;
        await AskAsync(second, Initialize);
        await server.StopAsync();
        await server.StopAsync();
        await Task.Delay(200);

        Assert.AreEqual(0, failures);
        Assert.IsTrue((await first.Input.ReadAsync()).IsCompleted);
    }

    /// <summary>The server ends with code 1 here, which looks like a crash to the extension.</summary>
    [TestMethod]
    public async Task CrashIsReportedOnceAndTheServerCanStartAgain()
    {
        await using EditorServer server = Create(HostProcessTests.HostAssembly);
        IDuplexPipe connection = (await server.StartAsync(EditorOptions.Default, CancellationToken.None))!;

        await SendAsync(connection, """{"jsonrpc":"2.0","method":"exit"}""");
        string message = await failure.Task.WaitAsync(TimeSpan.FromSeconds(20));
        server.ReportFailure();
        IDuplexPipe again = (await server.StartAsync(EditorOptions.Default, CancellationToken.None))!;

        StringAssert.Contains(message, "TalosStep");
        Assert.AreEqual(1, failures);
        StringAssert.Contains(await AskAsync(again, Initialize), "completionProvider");
        Assert.IsTrue(log.Messages.Any(line => line.Contains("ended with code 1")));
    }

    [TestMethod]
    public async Task ServerThatCannotStartIsReported()
    {
        await using EditorServer server = Create(HostProcessTests.HostAssembly + ".missing");
        Assert.IsNull(await server.StartAsync(EditorOptions.Default, CancellationToken.None));
        Assert.AreEqual(1, failures);

        await using EditorServer noRuntime = new(new HostProgram(new FakeDotnet(null, null), HostProcessTests.HostAssembly, log), documents, log);
        string? message = null;
        noRuntime.Failed += text => message = text;
        Assert.IsNull(await noRuntime.StartAsync(EditorOptions.Default, CancellationToken.None));
        StringAssert.Contains(message, ".NET 10");
    }

    [TestMethod]
    public async Task StartCanBeCanceled()
    {
        await using EditorServer server = Create(HostProcessTests.HostAssembly);
        using CancellationTokenSource source = new();
        await source.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => server.StartAsync(EditorOptions.Default, source.Token));
        Assert.AreEqual(0, failures);
    }

    [TestMethod]
    public void RestartReachesTheProvider()
    {
        EditorServer server = Create(HostProcessTests.HostAssembly);
        server.RequestRestart();
        int restarts = 0;
        server.RestartRequested += () => restarts++;

        server.RequestRestart();

        Assert.AreEqual(1, restarts);

        // A failure before a provider listens goes nowhere.
        new EditorServer(new HostProgram(new FakeDotnet(null, null), HostProcessTests.HostAssembly, log), documents, log).ReportFailure();
        Assert.AreEqual(0, failures);
    }

    private EditorServer Create(string assembly)
    {
        EditorServer server = new(new HostProgram(DotnetCommand.Installed(), assembly, log), documents, log);
        server.Failed += message =>
        {
            Interlocked.Increment(ref failures);
            failure.TrySetResult(message);
        };
        return server;
    }

    private static async Task WaitForAsync(IDuplexPipe connection, string text)
    {
        string all = string.Empty;
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (!all.Contains(text, StringComparison.Ordinal))
        {
            ReadResult result = await connection.Input.ReadAsync(limit.Token);
            all += Encoding.UTF8.GetString(result.Buffer.ToArray());
            connection.Input.AdvanceTo(result.Buffer.End);
        }
    }

    private static async Task SendAsync(IDuplexPipe connection, string message) =>
        await connection.Output.WriteAsync(Encoding.UTF8.GetBytes($"Content-Length: {message.Length}\r\n\r\n{message}"));

    private static async Task<string> AskAsync(IDuplexPipe connection, string message)
    {
        await SendAsync(connection, message);
        ReadResult result = await connection.Input.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
        string answer = Encoding.UTF8.GetString(result.Buffer.ToArray());
        connection.Input.AdvanceTo(result.Buffer.End);
        return answer;
    }
}
