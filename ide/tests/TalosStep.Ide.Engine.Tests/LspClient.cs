using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using TalosStep.Ide.Host;
using TalosStep.Ide.Host.Lsp;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>
/// Writes and reads the bytes of the protocol without the library of the server, so an error in that library cannot hide in both sides.
/// </summary>
internal sealed class LspClient : IAsyncDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private readonly Stream output;
    private readonly Task reading;
    private readonly Process? process;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode>> requests = new();
    private readonly Channel<JsonNode> diagnostics = Channel.CreateUnbounded<JsonNode>();
    private readonly Channel<JsonNode> messages = Channel.CreateUnbounded<JsonNode>();
    private readonly Channel<JsonNode> orphans = Channel.CreateUnbounded<JsonNode>();
    private int lastId;

    private LspClient(Stream input, Stream output, Task<int> exitCode, Process? process)
    {
        this.output = output;
        this.process = process;
        ExitCode = exitCode;
        reading = ReadAsync(input);
    }

    /// <summary>The resident memory of the server, which has its own process.</summary>
    public double MemoryMegabytes
    {
        get
        {
            process!.Refresh();
            return process.WorkingSet64 / 1048576.0;
        }
    }

    /// <summary>The end of the server.</summary>
    public Task<int> ExitCode { get; }

    /// <summary>What the server wrote to its log.</summary>
    public Func<string> Log { get; private init; } = () => string.Empty;

    /// <summary>Starts the executable that the extension starts.</summary>
    public static LspClient StartProcess(params string[] arguments)
    {
        ProcessStartInfo start = new("dotnet")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string argument in arguments.Prepend("lsp").Prepend(typeof(HostApplication).Assembly.Location))
        {
            start.ArgumentList.Add(argument);
        }

        Process process = Process.Start(start)!;
        StringBuilder log = new();
        process.ErrorDataReceived += (_, line) =>
        {
            lock (log)
            {
                log.AppendLine(line.Data);
            }
        };
        process.BeginErrorReadLine();
        return new LspClient(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, WaitAsync(process), process)
        {
            Log = () =>
            {
                lock (log)
                {
                    return log.ToString();
                }
            },
        };

        static async Task<int> WaitAsync(Process process)
        {
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
    }

    /// <summary>Runs the same server inside the test, where the coverage is measured.</summary>
    public static LspClient StartInside(CancellationToken cancellationToken = default, string pipeName = "")
    {
        Pipe toServer = new();
        Pipe toClient = new();
        StringWriter log = new();
        Task<int> server = LspServer.RunAsync(
            toServer.Reader.AsStream(), toClient.Writer.AsStream(), TextWriter.Synchronized(log), new HostOptions("lsp", pipeName, 0),
            TimeSpan.FromMilliseconds(50), cancellationToken);
        return new LspClient(toClient.Reader.AsStream(), toServer.Writer.AsStream(), server, null) { Log = log.ToString };
    }

    /// <summary>Sends "initialize" for a client that can do everything, or nothing.</summary>
    public async Task<JsonNode> InitializeAsync(bool isRich = true, string? locale = "en")
    {
        object textDocument = isRich
            ? new
            {
                completion = new { completionItem = new { snippetSupport = true, documentationFormat = new[] { "markdown" } } },
                hover = new { contentFormat = new[] { "markdown", "plaintext" } },
                documentSymbol = new { hierarchicalDocumentSymbolSupport = true },
                codeAction = new { codeActionLiteralSupport = new { codeActionKind = new { valueSet = new[] { "quickfix" } } } },
                rename = new { prepareSupport = true },
            }
            : new { };
        object workspace = isRich
            ? new { applyEdit = true, workspaceEdit = new { documentChanges = true, resourceOperations = new[] { "create", "rename", "delete" } } }
            : new { };
        JsonNode answer = await RequestAsync("initialize", new { processId = (int?)null, rootUri = (string?)null, locale, capabilities = new { textDocument, workspace } });
        await NotifyAsync("initialized", new { });
        return answer["result"]!;
    }

    public Task OpenAsync(string path, string text, int version = 1) => NotifyAsync(
        "textDocument/didOpen", new { textDocument = new { uri = UriOf(path), languageId = "talosstep-gherkin", version, text } });

    public Task ChangeAsync(string path, string text, int version) => NotifyAsync(
        "textDocument/didChange", new { textDocument = new { uri = UriOf(path), version }, contentChanges = new[] { new { text } } });

    public Task NotifyAsync(string method, string path) => NotifyAsync(method, new { textDocument = new { uri = UriOf(path) } });

    public Task NotifyAsync(string method, object? parameters) => SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters }));

    public Task<JsonNode> RequestAsync(string method, string path, int line, int character) =>
        RequestAsync(method, new { textDocument = new { uri = UriOf(path) }, position = new { line, character } });

    public async Task<JsonNode> RequestAsync(string method, object? parameters)
    {
        (_, Task<JsonNode> answer) = await BeginAsync(method, parameters);
        return await answer;
    }

    /// <summary>Sends a request and returns before its answer.</summary>
    public async Task<(int Id, Task<JsonNode> Answer)> BeginAsync(string method, object? parameters)
    {
        int id = Interlocked.Increment(ref lastId);
        TaskCompletionSource<JsonNode> source = new(TaskCreationOptions.RunContinuationsAsynchronously);
        requests[id] = source;
        await SendAsync(parameters is null
            ? JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method })
            : JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters }));
        return (id, source.Task.WaitAsync(Limit));
    }

    public async Task SendAsync(string content)
    {
        byte[] body = Encoding.UTF8.GetBytes(content);
        await output.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
        await output.WriteAsync(body);
        await output.FlushAsync();
    }

    /// <summary>Ignores diagnostics until the ones that the test waits for.</summary>
    public async Task<JsonNode> DiagnosticsAsync(string path, Func<JsonArray, bool>? isExpected = null)
    {
        using CancellationTokenSource timeout = new(Limit);
        while (true)
        {
            JsonNode message = await diagnostics.Reader.ReadAsync(timeout.Token);
            if (message["uri"]!.GetValue<string>() == UriOf(path) && (isExpected is null || isExpected(message["diagnostics"]!.AsArray())))
            {
                return message;
            }
        }
    }

    /// <summary>Waits for the diagnostics of one version of a file, also when it has no problem.</summary>
    public async Task VersionAsync(string path, int version)
    {
        while ((await DiagnosticsAsync(path))["version"]?.GetValue<int>() != version)
        {
        }
    }

    /// <summary>The next request or notification of the server that is not about diagnostics.</summary>
    public async Task<JsonNode> MessageAsync(string method)
    {
        JsonNode message = await messages.Reader.ReadAsync().AsTask().WaitAsync(Limit);
        return message["method"]!.GetValue<string>() == method ? message : throw new InvalidDataException("Another message came: " + message.ToJsonString());
    }

    /// <summary>Answers a request of the server.</summary>
    public Task AnswerAsync(JsonNode request, object? result) =>
        SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = request["id"], result }));

    /// <summary>The next answer without the id of a request.</summary>
    public async Task<JsonNode> OrphanAsync() => await orphans.Reader.ReadAsync().AsTask().WaitAsync(Limit);

    /// <summary>All diagnostics that arrived and that nobody read.</summary>
    public IReadOnlyList<JsonNode> TakeDiagnostics()
    {
        List<JsonNode> result = [];
        while (diagnostics.Reader.TryRead(out JsonNode? message))
        {
            result.Add(message);
        }

        return result;
    }

    public async Task<int> EndAsync()
    {
        await RequestAsync("shutdown", null);
        await NotifyAsync("exit", (object?)null);
        return await ExitCode.WaitAsync(Limit);
    }

    public void CloseInput() => output.Dispose();

    public static string UriOf(string path) => new Uri(Path.GetFullPath(path)).AbsoluteUri;

    public async ValueTask DisposeAsync()
    {
        await output.DisposeAsync();
        if (process is not null)
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }

        await Task.WhenAny(ExitCode, Task.Delay(Limit));
        process?.Dispose();
        await Task.WhenAny(reading, Task.Delay(Limit));
    }

    /// <summary>Any byte outside the protocol makes this fail, and with it every wait of the test.</summary>
    private async Task ReadAsync(Stream input)
    {
        try
        {
            while (await ReadHeaderAsync(input) is { } length)
            {
                byte[] body = new byte[length];
                await input.ReadExactlyAsync(body);
                JsonNode message = JsonNode.Parse(body)!;
                if (message["method"] is { } method)
                {
                    if (method.GetValue<string>() == "textDocument/publishDiagnostics")
                    {
                        diagnostics.Writer.TryWrite(message["params"]!);
                    }
                    else if (method.GetValue<string>() != "$/cancelRequest")
                    {
                        messages.Writer.TryWrite(message);
                    }
                }
                else if (message["id"] is { } id)
                {
                    requests[id.GetValue<int>()].TrySetResult(message);
                }
                else
                {
                    orphans.Writer.TryWrite(message);
                }
            }

            End(new EndOfStreamException());
        }
        catch (Exception exception)
        {
            End(exception);
        }
    }

    private void End(Exception reason)
    {
        diagnostics.Writer.TryComplete(reason);
        orphans.Writer.TryComplete(reason);
        messages.Writer.TryComplete(reason);
        foreach (TaskCompletionSource<JsonNode> request in requests.Values)
        {
            request.TrySetException(reason);
        }
    }

    private static async Task<int?> ReadHeaderAsync(Stream input)
    {
        int? length = null;
        StringBuilder line = new();
        byte[] one = new byte[1];
        while (await input.ReadAsync(one) == 1)
        {
            if (one[0] != '\n')
            {
                line.Append((char)one[0]);
                continue;
            }

            string header = line.ToString().TrimEnd('\r');
            line.Clear();
            if (header.Length == 0)
            {
                return length ?? throw new InvalidDataException("No length.");
            }

            string[] parts = header.Split(": ");
            length = parts[0] switch
            {
                "Content-Length" => int.Parse(parts[1], CultureInfo.InvariantCulture),
                "Content-Type" => length,
                _ => throw new InvalidDataException("The output has something that is not the protocol."),
            };
        }

        return line.Length == 0 ? null : throw new InvalidDataException("The output ended inside a header.");
    }
}
