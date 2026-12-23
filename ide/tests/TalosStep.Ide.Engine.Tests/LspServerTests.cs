using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Host;
using TalosStep.Ide.Host.Lsp;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Each session runs against the real executable over its standard streams, and again inside the test to measure the coverage.</summary>
[TestClass]
public sealed class LspServerTests
{
    private const string Start = "Feature: F\n@A-1\nScenario: s\n";

    private readonly EditorProject project = new();
    private LspClient client = null!;

    [TestCleanup]
    public async Task Cleanup()
    {
        if (client is not null)
        {
            await client.DisposeAsync();
        }

        project.Dispose();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SessionFollowsTheLifecycle(bool isReal)
    {
        Launch(isReal);

        JsonNode early = await client.RequestAsync("textDocument/hover", "/a.feature", 0, 0);
        JsonNode result = await client.InitializeAsync();
        JsonNode again = await client.RequestAsync("initialize", new { capabilities = new { } });
        JsonNode shutdown = await client.RequestAsync("shutdown", null);
        JsonNode late = await client.RequestAsync("shutdown", null);
        await client.NotifyAsync("exit", (object?)null);

        Assert.AreEqual(LspServer.ServerNotInitialized, CodeOf(early));
        Assert.AreEqual("TalosStep", result["serverInfo"]!["name"]!.GetValue<string>());
        Assert.AreEqual(HostApplication.Version, result["serverInfo"]!["version"]!.GetValue<string>());
        Assert.AreEqual(
            """{"textDocumentSync":{"openClose":true,"change":1,"save":{"includeText":false}},"completionProvider":{"triggerCharacters":[" ","@","|","<"],"resolveProvider":true},"hoverProvider":true,"documentSymbolProvider":true,"documentFormattingProvider":true,"definitionProvider":true,"referencesProvider":true,"codeActionProvider":{"codeActionKinds":["quickfix"]},"executeCommandProvider":{"commands":["talosStep.applyChange"]},"renameProvider":{"prepareProvider":true}}""",
            result["capabilities"]!.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Assert.AreEqual(-32600, CodeOf(again));
        Assert.IsTrue(shutdown.AsObject().ContainsKey("result"));
        Assert.IsNull(shutdown["result"]);
        Assert.AreEqual(-32600, CodeOf(late));
        Assert.AreEqual(ExitCodes.Success, await client.ExitCode.WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ExitWithoutShutdownIsAnError(bool isReal)
    {
        Launch(isReal);
        await client.InitializeAsync();

        await client.NotifyAsync("exit", (object?)null);

        Assert.AreEqual(ExitCodes.ExitWithoutShutdown, await client.ExitCode.WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ClosedInputEndsTheServer(bool isReal)
    {
        Launch(isReal);
        await client.InitializeAsync();

        client.CloseInput();

        Assert.AreEqual(ExitCodes.Success, await client.ExitCode.WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [TestMethod]
    public async Task CancellationEndsServer()
    {
        using CancellationTokenSource source = new();
        client = LspClient.StartInside(source.Token);
        await client.InitializeAsync();

        await source.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => client.ExitCode);
    }

    /// <summary>Scenario @IDE-003. The Error List of Visual Studio shows what this message carries.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RepeatedCaseIdIsReportedWithoutABuild(bool isReal)
    {
        project.WriteSuite("Login", ".Define(\"a\", (w, s) => { })");
        string text = "Feature: F\r\nScenario Outline: s\r\n  Given a\r\n  Examples:\r\n    | caseId  |\r\n    | XML-001 |\r\n";
        string path = project.Write("Login.feature", text);
        Launch(isReal);
        await client.InitializeAsync();
        await client.OpenAsync(path, text);
        JsonNode clean = await client.DiagnosticsAsync(path);

        await client.ChangeAsync(path, text + "    | XML-002 |\r\n", 2);
        await client.ChangeAsync(path, text + "    | XML-002 |\r\n    | XML-002 |\r\n", 3);
        JsonNode found = await client.DiagnosticsAsync(path, items => items.Count > 0);

        Assert.IsEmpty(clean["diagnostics"]!.AsArray());
        Assert.AreEqual(3, found["version"]!.GetValue<int>());
        JsonNode problem = found["diagnostics"]!.AsArray().Single()!;
        Assert.AreEqual("TSG005", problem["code"]!.GetValue<string>());
        Assert.AreEqual(1, problem["severity"]!.GetValue<int>());
        Assert.AreEqual("TalosStep", problem["source"]!.GetValue<string>());
        Assert.AreEqual("""{"start":{"line":7,"character":6},"end":{"line":7,"character":13}}""", problem["range"]!.ToJsonString());
        Assert.AreEqual(LspClient.UriOf(path), problem["relatedInformation"]![0]!["location"]!["uri"]!.GetValue<string>());
        Assert.IsFalse(Directory.Exists(project.Folder.PathOf("P/bin")) || Directory.Exists(project.Folder.PathOf("P/obj")));
        Assert.AreEqual(string.Empty, client.Log());
        Assert.AreEqual(ExitCodes.Success, await client.EndAsync());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SaveValidatesAndCloseRemovesTheDiagnostics(bool isReal)
    {
        string path = project.Write("Login.feature", Start + "Given a");
        Launch(isReal);
        await client.InitializeAsync();
        await client.OpenAsync(path, Start + "Given a");
        await client.DiagnosticsAsync(path, items => items.Count == 1);

        await client.NotifyAsync("textDocument/didSave", path);
        JsonNode saved = await client.DiagnosticsAsync(path);
        await client.NotifyAsync("textDocument/didClose", path);
        JsonNode closed = await client.DiagnosticsAsync(path);

        Assert.AreEqual("TSG003", saved["diagnostics"]!.AsArray().Single()!["code"]!.GetValue<string>());
        Assert.IsEmpty(closed["diagnostics"]!.AsArray());
        Assert.AreEqual(ExitCodes.Success, await client.EndAsync());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RequestsUseTheTextOfTheEditor(bool isReal)
    {
        project.WriteSuite("Login", @".Define<int>(@""I submit (\d+) file"", s => 1, (w, n, s) => w.Run(""x""))");
        string path = project.Write("Login.feature", "old");
        string text = Start + "Given I submit 1 file\n|a|\n|bb|\nWhen sub";
        Launch(isReal);
        await client.InitializeAsync();
        await client.OpenAsync(path, text);

        JsonNode list = (await client.RequestAsync("textDocument/completion", path, 6, 8))["result"]!;
        JsonNode item = list["items"]!.AsArray().Single()!;
        item["fromTheClient"] = 7;
        JsonNode resolved = (await client.RequestAsync("completionItem/resolve", item))["result"]!;
        JsonNode hover = (await client.RequestAsync("textDocument/hover", path, 3, 8))["result"]!;
        JsonNode nothing = await client.RequestAsync("textDocument/hover", path, 0, 0);
        JsonNode symbols = (await client.RequestAsync("textDocument/documentSymbol", Document(path)))["result"]!;
        JsonNode edits = (await client.RequestAsync("textDocument/formatting", Document(path)))["result"]!;

        Assert.IsTrue(list["isIncomplete"]!.GetValue<bool>());
        Assert.AreEqual("I submit {1} file", item["label"]!.GetValue<string>());
        Assert.AreEqual("sub", item["filterText"]!.GetValue<string>());
        Assert.AreEqual(2, item["insertTextFormat"]!.GetValue<int>());
        Assert.AreEqual("I submit ${1:1} file", item["textEdit"]!["newText"]!.GetValue<string>());
        Assert.IsNull(item["documentation"]);
        Assert.AreEqual("markdown", resolved["documentation"]!["kind"]!.GetValue<string>());
        StringAssert.Contains(resolved["documentation"]!["value"]!.GetValue<string>(), "w.Run(\"x\")");
        Assert.AreEqual(7, resolved["fromTheClient"]!.GetValue<int>());
        StringAssert.Contains(hover["contents"]!["value"]!.GetValue<string>(), "AppContext");
        Assert.IsNull(nothing["result"]);
        Assert.AreEqual("F", symbols[0]!["name"]!.GetValue<string>());
        Assert.AreEqual("s", symbols[0]!["children"]![0]!["name"]!.GetValue<string>());
        CollectionAssert.AreEqual(new[] { "| a  |", "| bb |" }, edits.AsArray().Select(edit => edit!["newText"]!.GetValue<string>()).ToArray());
    }

    [TestMethod]
    public async Task SimpleClientGetsPlainAnswers()
    {
        project.WriteSuite("Login", @".Define<int>(@""I submit (\d+) file"", s => 1, (w, n, s) => { })");
        string text = "Feature: F\nBackground:\nGiven I submit 1 file\nRule: r\nScenario Outline: s\nGiven I submit 2 file\nExamples:\n| caseId |\n| A |\nScenario: t\nGiven a";
        string path = project.Write("Login.feature", text);
        client = LspClient.StartInside();
        await client.InitializeAsync(isRich: false);
        await client.OpenAsync(path, text);

        JsonNode item = (await client.RequestAsync("textDocument/completion", path, 5, 6))["result"]!["items"]![0]!;
        JsonNode resolved = (await client.RequestAsync("completionItem/resolve", item))["result"]!;
        JsonNode keyword = (await client.RequestAsync("textDocument/completion", path, 6, 1))["result"]!["items"]![0]!;
        JsonNode same = (await client.RequestAsync("completionItem/resolve", keyword))["result"]!;
        item["data"]!["line"] = 99;
        JsonNode moved = (await client.RequestAsync("completionItem/resolve", item))["result"]!;
        JsonNode symbols = (await client.RequestAsync("textDocument/documentSymbol", Document(path)))["result"]!;

        Assert.AreEqual("I submit ", item["textEdit"]!["newText"]!.GetValue<string>());
        Assert.AreEqual(1, item["insertTextFormat"]!.GetValue<int>());
        Assert.AreEqual("plaintext", resolved["documentation"]!["kind"]!.GetValue<string>());
        Assert.AreEqual("Example", keyword["label"]!.GetValue<string>());
        Assert.IsNull(same["documentation"]);
        Assert.IsNull(moved["documentation"]);
        CollectionAssert.AreEqual(
            new[] { "F  2", "Background F 9", "r F 3", "s r 6", "Examples s 18", "t r 6" },
            symbols.AsArray().Select(symbol => $"{symbol!["name"]} {symbol["containerName"]} {symbol["kind"]}").ToArray());
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("""{"capabilities":{}}""")]
    [DataRow("""{"capabilities":{"textDocument":{"completion":{}}}}""")]
    [DataRow("""{"capabilities":{"textDocument":{"completion":{"completionItem":{}},"hover":{},"documentSymbol":{}}}}""")]
    [DataRow("""{"capabilities":{"textDocument":{"completion":{"completionItem":{"documentationFormat":["plaintext"]}},"hover":{"contentFormat":["plaintext"]},"documentSymbol":{"hierarchicalDocumentSymbolSupport":false}}}}""")]
    public async Task EveryCapabilityIsOptional(string parameters)
    {
        project.WriteSuite("Login", ".Define(\"a\", (w, s) => { })");
        string path = project.Write("Login.feature", "Feature: F\nScenario: s\nGiven a");
        client = LspClient.StartInside();

        JsonNode answer = await client.RequestAsync("initialize", JsonNode.Parse(parameters));

        Assert.IsNotNull(answer["result"]!["capabilities"]);
        await client.OpenAsync(path, "Feature: F\nScenario: s\nGiven a");
        JsonNode hover = await client.RequestAsync("textDocument/hover", path, 2, 7);
        Assert.AreEqual("plaintext", hover["result"]!["contents"]!["kind"]!.GetValue<string>());
    }

    /// <summary>Paths come from the client, so an odd one can fail anywhere. The text of the failure stays in the process.</summary>
    [TestMethod]
    public async Task UnexpectedFailureHasNoDetails()
    {
        client = LspClient.StartInside();
        await client.InitializeAsync();

        JsonNode answer = await client.RequestAsync("textDocument/hover", new { textDocument = new { uri = "file:///p/a%00.feature" }, position = new { line = 0, character = 0 } });

        Assert.AreEqual(-32603, CodeOf(answer));
        Assert.AreEqual("The request failed: ArgumentException.", answer["error"]!["message"]!.GetValue<string>());
    }

    [TestMethod]
    [DataRow("Fea\u2588", 14)]
    [DataRow("@T\u2588", 12)]
    [DataRow("Feature: F\nScenario: s\nGiven a\n|\u2588", 22)]
    [DataRow("Feature: F\nScenario Outline: s\nGiven <\u2588\nExamples:\n| v |", 5)]
    public async Task EveryItemHasAKind(string marked, int kind)
    {
        project.Write("Other.feature", "@Tag\nFeature: O\nScenario: s\nGiven a\n| x |");
        (string text, var position) = EditorProject.ReadCursor(marked);
        string path = project.Write("Login.feature", text);
        client = LspClient.StartInside();
        await client.InitializeAsync();
        await client.OpenAsync(path, text);

        JsonNode answer = await client.RequestAsync("textDocument/completion", path, position.Line, position.Character);

        Assert.AreEqual(kind, answer["result"]!["items"]![0]!["kind"]!.GetValue<int>());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task MalformedMessagesDoNotEndTheSession(bool isReal)
    {
        string path = project.Write("Login.feature", Start + "Given a");
        Launch(isReal);
        await client.InitializeAsync();

        await client.SendAsync("{ this is not JSON");
        JsonNode broken = await client.OrphanAsync();
        await client.SendAsync("[]");
        JsonNode wrongShape = await client.OrphanAsync();
        JsonNode parameters = await client.RequestAsync("textDocument/hover", new { position = "text" });
        JsonNode missing = await client.RequestAsync("textDocument/hover", new { });
        JsonNode empty = await client.RequestAsync("textDocument/hover", new { textDocument = new { uri = (string?)null }, position = new { line = 0, character = 0 } });
        JsonNode unknown = await client.RequestAsync("textDocument/unknown", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = 5 });
        await client.OpenAsync(path, Start + "Given a");
        JsonNode symbols = await client.RequestAsync("textDocument/documentSymbol", Document(path));

        Assert.AreEqual(-32700, CodeOf(broken));
        Assert.AreEqual(-32700, CodeOf(wrongShape));
        Assert.AreEqual(-32602, CodeOf(parameters));
        Assert.AreEqual(-32602, CodeOf(missing));
        Assert.AreEqual(-32602, CodeOf(empty));
        Assert.AreEqual(-32601, CodeOf(unknown));
        Assert.HasCount(1, symbols["result"]!.AsArray());
        Assert.AreEqual(ExitCodes.Success, await client.EndAsync());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RequestCanBeCanceled(bool isReal)
    {
        // Every evaluation of this pattern needs its full time limit, so the answer takes several seconds.
        project.WriteSuite("Login", [.. Enumerable.Range(0, 40).Select(index => $".Define<int>(\"(a+)+$|{index}\", s => 1, (w, n, s) => {{ }})")]);
        string slow = new string('a', 60) + "!";
        string text = Start + string.Join('\n', Enumerable.Range(0, 20).Select(index => $"Given {slow}{index}\n| v{index} |"));
        string path = project.Write("Login.feature", "Feature: F");
        Launch(isReal);
        await client.InitializeAsync();
        await client.OpenAsync(path, text);

        (int id, Task<JsonNode> answer) = await client.BeginAsync(
            "textDocument/completion", new { textDocument = new { uri = LspClient.UriOf(path) }, position = new { line = 4, character = 1 } });
        await client.NotifyAsync("$/cancelRequest", new { id });
        JsonNode canceled = await answer;
        JsonNode next = await client.RequestAsync("textDocument/formatting", Document(path));

        Assert.AreEqual(-32800, CodeOf(canceled));
        Assert.IsNull(next["error"]);
    }

    /// <summary>Another extension can take care of these files.</summary>
    [TestMethod]
    public async Task FilesOutsideATalosStepProjectAreIgnored()
    {
        string other = project.Folder.Write("Other/a.feature", "nothing");
        project.Folder.Write("Other/Other.csproj", "<Project />");
        client = LspClient.StartInside();
        await client.InitializeAsync();

        foreach (string uri in new[] { LspClient.UriOf(other), "untitled:a.feature", "not an address", LspClient.UriOf(project.ProjectFile) })
        {
            object document = new { uri, version = 1, text = "nothing" };
            await client.NotifyAsync("textDocument/didOpen", new { textDocument = document });
            await client.NotifyAsync("textDocument/didChange", new { textDocument = document, contentChanges = new[] { new { text = "x" } } });
            foreach (string method in new[] { "textDocument/completion", "textDocument/hover", "textDocument/documentSymbol", "textDocument/formatting" })
            {
                JsonNode answer = await client.RequestAsync(method, new { textDocument = document, position = new { line = 0, character = 0 } });
                Assert.IsNull(answer["result"], method);
                Assert.IsNull(answer["error"], method);
            }

            await client.NotifyAsync("textDocument/didClose", new { textDocument = document });
            await client.NotifyAsync("textDocument/didSave", new { textDocument = document });
        }

        await client.RequestAsync("textDocument/hover", other, 0, 0);
        Assert.IsEmpty(client.TakeDiagnostics());
        Assert.AreEqual(string.Empty, client.Log());
    }

    [TestMethod]
    public async Task DocumentMessagesOutsideASessionAreIgnored()
    {
        string path = project.Write("Login.feature", "nothing");
        client = LspClient.StartInside();

        await SendAllAsync();
        await client.InitializeAsync();
        await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri = LspClient.UriOf(path) }, contentChanges = Array.Empty<object>() });
        await client.RequestAsync("shutdown", null);
        await SendAllAsync();
        Assert.AreEqual(-32600, CodeOf(await client.RequestAsync("shutdown", null)));

        Assert.IsEmpty(client.TakeDiagnostics());

        async Task SendAllAsync()
        {
            await client.OpenAsync(path, "nothing");
            await client.ChangeAsync(path, "nothing", 2);
            await client.NotifyAsync("textDocument/didSave", path);
            await client.NotifyAsync("textDocument/didClose", path);
        }
    }

    private static int CodeOf(JsonNode answer) => answer["error"]!["code"]!.GetValue<int>();

    private static object Document(string path) => new { textDocument = new { uri = LspClient.UriOf(path) } };

    private void Launch(bool isReal) => client = isReal ? LspClient.StartProcess() : LspClient.StartInside();
}
