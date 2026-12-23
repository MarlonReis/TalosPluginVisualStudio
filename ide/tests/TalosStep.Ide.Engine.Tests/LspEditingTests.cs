using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StreamJsonRpc;
using TalosStep.Ide.Host.Lsp;
using TalosStep.Ide.Host.Resources;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Navigation and edits over the protocol, against the real executable and again inside the test.</summary>
[TestClass]
public sealed class LspEditingTests
{
    private const string Feature = "Feature: Audit\n@A-1\nScenario: s\n  Given ready\n  And 2 items\n  Then done\n";
    private const string Suite = "static class AuditFeatureTests { static object Bind(ScenarioCase item) => new Bindings<int>()\n    .Define(\"ready\", (w, s) => { })\n    .Bind(item); }\n";

    private readonly EditorProject project = new();
    private LspClient client = null!;

    [TestCleanup]
    public async Task Cleanup()
    {
        await client.DisposeAsync();
        project.Dispose();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task DefinitionAndReferencesHaveExactPlaces(bool isReal)
    {
        await StartAsync(isReal);
        string suite = project.Write("S.cs", Suite.Replace("\n    .Bind", "\n    .Define(\"re.*\", (m, s) => 0, (w, v, t) => null!)\n    .Bind", StringComparison.Ordinal));
        string path = await OpenAsync("Audit.feature", Feature);
        string other = project.Write("Other.feature", "Feature: O\nScenario: s\nWhen ready");

        JsonNode definitions = await client.RequestAsync("textDocument/definition", path, 3, 10);
        JsonNode none = await client.RequestAsync("textDocument/definition", path, 4, 10);
        JsonNode references = await ReferencesAsync(path, 3, new { includeDeclaration = true });
        JsonNode uses = await ReferencesAsync(path, 3, new { });

        CollectionAssert.AreEqual(
            new[] { $"{LspClient.UriOf(suite)} 1:5-1:11", $"{LspClient.UriOf(suite)} 2:5-2:11" }, Places(definitions));
        Assert.AreEqual(0, Places(none).Length);
        CollectionAssert.AreEqual(new[] { $"{LspClient.UriOf(path)} 3:8-3:13", $"{LspClient.UriOf(other)} 2:5-2:10" }, Places(uses));
        CollectionAssert.AreEqual(Places(definitions).Concat(Places(uses)).ToArray(), Places(references));
        CollectionAssert.AreEqual(Places(uses), Places(await ReferencesAsync(path, 3, null)));
        CollectionAssert.AreEqual(Places(uses), Places(await ReferencesAsync(path, 3, new { includeDeclaration = false })));
        Assert.AreEqual(0, Places(await ReferencesAsync(path, 0, null)).Length);
    }

    /// <summary>The user accepts the action, the client applies the edit, and the diagnostic disappears.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task MissingStepIsGenerated(bool isReal)
    {
        await StartAsync(isReal);
        string suite = project.Write("S.cs", Suite);
        string path = await OpenAsync("Audit.feature", Feature);
        await client.DiagnosticsAsync(path, items => items.Count == 2);

        JsonArray actions = await ActionsAsync(path, 4);
        JsonNode request = await AcceptAsync(actions[2]!);
        File.WriteAllText(suite, Apply(request["params"]!["edit"]!, Suite));
        await client.DiagnosticsAsync(path, items => items.Count == 0);

        CollectionAssert.AreEqual(
            new[]
            {
                "Generate step definition in S.cs", "Generate step definition that reads the values, in S.cs", "Generate all missing steps (2) in S.cs",
            },
            actions.Select(TitleOf).ToArray());
        Assert.AreEqual("quickfix", actions[0]!["kind"]!.GetValue<string>());
        Assert.AreEqual("Generate all missing steps (2) in S.cs", request["params"]!["label"]!.GetValue<string>());
        Assert.AreEqual(0, (await ActionsAsync(path, 3)).Count);
        JsonNode bare = await client.RequestAsync(
            "textDocument/codeAction", new { textDocument = new { uri = LspClient.UriOf(path) }, range = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 0 } } });
        Assert.AreEqual(0, bare["result"]!.AsArray().Count);
        Assert.AreEqual(0, (await ActionsAsync(path, 4, "refactor")).Count);
        Assert.AreEqual(0, (await ActionsAsync(path, 4, "quickfix")).Count);
    }

    [TestMethod]
    public async Task FileThatChangedIsNotEdited()
    {
        await StartAsync(false);
        string suite = project.Write("S.cs", Suite);
        string path = await OpenAsync("Audit.feature", Feature);
        JsonNode action = (await ActionsAsync(path, 4))[0]!;

        // The C# file, the feature, and then the step itself.
        project.Write("S.cs", "// Note.\n" + Suite);
        await RefuseAsync(action);
        project.Write("S.cs", Suite);
        await client.ChangeAsync(path, Feature + "\n", 2);
        await RefuseAsync(action);
        await client.ChangeAsync(path, Feature, 3);
        JsonNode moved = action.DeepClone();
        moved["command"]!["arguments"]![0]!["line"] = 3;
        await RefuseAsync(moved);
        moved["command"]!["arguments"]![0]!["line"] = 4;
        moved["command"]!["arguments"]![0]!["target"] = suite + ".cs";
        await RefuseAsync(moved);

        // The client refuses the edit.
        (_, Task<JsonNode> answer) = await ExecuteAsync(action);
        await client.AnswerAsync(await client.MessageAsync("workspace/applyEdit"), new { applied = false });
        StringAssert.Contains((await client.MessageAsync("window/showMessage"))["params"]!["message"]!.GetValue<string>(), "did not apply");
        await answer;

        async Task RefuseAsync(JsonNode refused)
        {
            JsonNode result = await (await ExecuteAsync(refused)).Answer;
            Assert.IsTrue(result.AsObject().ContainsKey("result"));
            JsonNode message = await client.MessageAsync("window/showMessage");
            Assert.AreEqual(2, message["params"]!["type"]!.GetValue<int>());
            StringAssert.Contains(message["params"]!["message"]!.GetValue<string>(), "Try again");
        }
    }

    [TestMethod]
    public async Task FirstDefinitionCreatesAFileInTheLanguageOfTheClient()
    {
        await StartAsync(false, locale: "pt-BR");
        string path = await OpenAsync("Audit.feature", "Feature: A\nScenario: s\nGiven 1 item");

        JsonArray actions = await ActionsAsync(path, 2);
        JsonArray changes = (await AcceptAsync(actions[0]!))["params"]!["edit"]!["documentChanges"]!.AsArray();

        CollectionAssert.AreEqual(
            new[]
            {
                "Gerar defini\u00E7\u00E3o do passo no novo arquivo AuditSteps.cs",
                "Gerar defini\u00E7\u00E3o do passo que l\u00EA os valores, no novo arquivo AuditSteps.cs",
            },
            actions.Select(TitleOf).ToArray());
        string uri = LspClient.UriOf(project.Folder.PathOf("P/AuditSteps.cs"));
        Assert.AreEqual($$"""{"kind":"create","uri":"{{uri}}"}""", changes[0]!.ToJsonString());
        Assert.AreEqual($$"""{"uri":"{{uri}}","version":null}""", changes[1]!["textDocument"]!.ToJsonString());
        StringAssert.Contains(changes[1]!["edits"]![0]!["newText"]!.GetValue<string>(), ".Define(\"1 item\"");
    }

    [TestMethod]
    public async Task AClientThatCannotApplyEditsGetsNoActions()
    {
        client = LspClient.StartInside();
        JsonNode result = await client.RequestAsync("initialize", new { capabilities = new { workspace = new { }, textDocument = new { rename = new { } } } });

        Assert.IsNull(result["result"]!["capabilities"]!["codeActionProvider"]);
        Assert.IsFalse(result["result"]!["capabilities"]!["renameProvider"]!["prepareProvider"]!.GetValue<bool>());
    }

    /// <summary>A client that cannot create files, and that only knows commands.</summary>
    [TestMethod]
    [DataRow("""{"workspace":{"applyEdit":true}}""")]
    [DataRow("""{"workspace":{"applyEdit":true,"workspaceEdit":{"documentChanges":true}}}""")]
    [DataRow("""{"workspace":{"applyEdit":true,"workspaceEdit":{"documentChanges":true,"resourceOperations":["rename"]}}}""")]
    public async Task SimpleClientGetsOnlyWhatItCanApply(string capabilities)
    {
        client = LspClient.StartInside();
        await client.RequestAsync("initialize", new { capabilities = JsonNode.Parse(capabilities) });
        string path = await OpenAsync("Audit.feature", Feature);
        Assert.AreEqual(0, (await ActionsAsync(path, 4)).Count);
        string suite = project.Write("S.cs", Suite);
        await client.DiagnosticsAsync(path, items => items.Count == 2);

        JsonNode command = (await ActionsAsync(path, 4))[0]!;
        JsonNode edit = (await AcceptAsync(new JsonObject { ["command"] = command.DeepClone() }))["params"]!["edit"]!;

        Assert.AreEqual("talosStep.applyChange", command["command"]!.GetValue<string>());
        Assert.AreEqual(!capabilities.Contains("documentChanges", StringComparison.Ordinal), edit["changes"]?[LspClient.UriOf(suite)] is not null);
    }

    [TestMethod]
    public async Task RepeatedIdUsesTheNextFreeOne()
    {
        await StartAsync(false);
        string path = await OpenAsync("Audit.feature", "Feature: A\n@T-01\nScenario: a\nGiven x\n@T-01\nScenario: b\nGiven x", 7);

        JsonNode action = (await ActionsAsync(path, 4)).Single()!;
        JsonNode change = (await AcceptAsync(action))["params"]!["edit"]!["documentChanges"]![0]!;

        Assert.AreEqual("Use next free case ID: T-02", TitleOf(action));
        path = await OpenAsync("Other.feature", "Feature: O\nScenario Outline: s\nGiven <n>\nExamples:\n| caseId | n |\n| a | 1 |\n| a | 2 |");
        project.Write("S.cs", Suite.Replace("\"ready\"", "\"1\"", StringComparison.Ordinal));
        Assert.AreEqual(0, (await ActionsAsync(path, 6)).Count);
        Assert.AreEqual(7, change["textDocument"]!["version"]!.GetValue<int>());
        Assert.AreEqual("""[{"range":{"start":{"line":4,"character":0},"end":{"line":4,"character":5}},"newText":"@T-02"}]""", change["edits"]!.ToJsonString());
    }

    [TestMethod]
    public async Task EachRepeatedIdIsCorrectedInItsOwnLine()
    {
        await StartAsync(false);
        string path = await OpenAsync("Audit.feature", "Feature: A\n@T-01\nScenario: a\nGiven x\n@T-01\nScenario: b\nGiven x\n@T-01\nScenario: c\nGiven x", 7);

        JsonNode change = (await AcceptAsync((await ActionsAsync(path, 7)).Single()!))["params"]!["edit"]!["documentChanges"]![0]!;

        Assert.AreEqual(7, change["edits"]![0]!["range"]!["start"]!["line"]!.GetValue<int>());
    }

    [TestMethod]
    [DataRow("other", null)]
    [DataRow("talosStep.applyChange", null)]
    [DataRow("talosStep.applyChange", 0)]
    public async Task UnknownCommandIsRefused(string command, int? count)
    {
        await StartAsync(false);

        JsonNode answer = await client.RequestAsync("workspace/executeCommand", new { command, arguments = count is null ? null : Array.Empty<object>() });

        Assert.AreEqual(-32602, answer["error"]!["code"]!.GetValue<int>());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RenameShowsTheFilesFirst(bool isReal)
    {
        await StartAsync(isReal);
        string suite = project.Write("S.cs", Suite);
        string path = await OpenAsync("Audit.feature", Feature);

        JsonNode range = (await client.RequestAsync("textDocument/prepareRename", path, 3, 10))["result"]!;
        JsonNode renamed = await RenameAsync(path, "prepared", "Rename");
        JsonNode canceled = await RenameAsync(path, "prepared", "Cancel");
        JsonNode closed = await RenameAsync(path, "prepared", null);
        JsonNode same = await (await BeginRenameAsync(path, 3, "ready")).Answer;

        Assert.AreEqual("""{"start":{"line":3,"character":8},"end":{"line":3,"character":13}}""", range.ToJsonString());
        JsonArray files = renamed["result"]!["documentChanges"]!.AsArray();
        CollectionAssert.AreEqual(
            new[] { LspClient.UriOf(suite), LspClient.UriOf(path) }, files.Select(file => file!["textDocument"]!["uri"]!.GetValue<string>()).ToArray());
        CollectionAssert.AreEqual(new[] { "\"prepared\"", "prepared" }, files.Select(file => file!["edits"]![0]!["newText"]!.GetValue<string>()).ToArray());
        Assert.IsNull(canceled["result"]);
        Assert.IsNull(closed["result"]);
        Assert.IsNull(same["result"]);
    }

    [TestMethod]
    public async Task UnsafeRenameIsExplained()
    {
        await StartAsync(false);
        string suite = project.Write("S.cs", Suite);
        string path = await OpenAsync("Audit.feature", Feature);

        StringAssert.Contains(ErrorOf(await client.RequestAsync("textDocument/prepareRename", path, 4, 5)), "No step definition");
        StringAssert.Contains(ErrorOf(await (await BeginRenameAsync(path, 3, "a <b>")).Answer), "one line");
        Assert.IsNull((await (await BeginRenameAsync("/elsewhere/a.feature", 3, "x")).Answer)["result"]);
        Assert.IsNull((await client.RequestAsync("textDocument/prepareRename", "/elsewhere/a.feature", 3, 5))["result"]);

        // The file changes, or stops to be a valid target, while the question is open.
        StringAssert.Contains(ErrorOf(await RenameAsync(path, "x", "Rename", () => project.Write("S.cs", "// Note.\n" + Suite))), "Try again");
        project.Write("S.cs", Suite);
        StringAssert.Contains(
            ErrorOf(await RenameAsync(path, "x", "Rename", () => CloseAsync(path).Wait())), "Try again");
        await OpenAsync("Audit.feature", Feature, 2);
        project.Write("S.cs", Suite.Replace("\n    .Bind", "\n    .Define(\"re.*\", (m, s) => 0, (w, v, t) => null!)\n    .Bind", StringComparison.Ordinal));
        await client.DiagnosticsAsync(path, items => items.Any(item => item!["code"]!.GetValue<string>() == "TSG004"));
        StringAssert.Contains(ErrorOf(await client.RequestAsync("textDocument/prepareRename", path, 3, 10)), "More than one");
        Assert.IsTrue(File.Exists(suite));
    }

    /// <summary>The C# that the user did not save counts, and the file on disk counts again when the editor closes.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task OpenSourcesAreUsed(bool isReal)
    {
        string name = TestPipe.NewName();
        client = isReal ? LspClient.StartProcess("--pipe", name) : LspClient.StartInside(pipeName: name);
        await client.InitializeAsync();
        string suite = project.Write("S.cs", Suite);
        string path = await OpenAsync("Audit.feature", Feature);
        await client.DiagnosticsAsync(path, items => items.Count == 2);
        await using NamedPipeClientStream pipe = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(20_000);
        using JsonRpc rpc = new(new HeaderDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter()));
        rpc.StartListening();
        string unsaved = "\n" + Suite.Replace("\n    .Bind", "\n    .Define(\"done\", (w, s) => { })\n    .Bind", StringComparison.Ordinal);

        await SendAsync(suite, unsaved);
        await client.DiagnosticsAsync(path, items => items.Count == 1);
        JsonNode edit = (await AcceptAsync((await ActionsAsync(path, 4))[0]!))["params"]!["edit"]!;
        File.SetLastWriteTimeUtc(suite, DateTime.UtcNow);
        Assert.AreEqual(1, (await ActionsAsync(path, 4)).Count(action => !TitleOf(action).Contains("values", StringComparison.Ordinal)));
        await SendAsync(path, "ignored");
        Assert.IsTrue(await SendAsync(suite, null));
        await client.DiagnosticsAsync(path, items => items.Count == 2);

        StringAssert.Contains(Apply(edit, unsaved), ".Define(\"done\", (w, s) => { })\n    .Define(\"2 items\"");
        Assert.AreEqual(0, await client.EndAsync());

        Task<bool> SendAsync(string file, string? text) => rpc.InvokeAsync<bool>(
            ProtocolInfo.ChangeDocumentsMethod, new ChangeDocumentsRequest { Changes = [new DocumentChange { Path = file, Version = 1, Text = text }] });
    }

    [TestMethod]
    public async Task ChannelEndsWithItsClient()
    {
        client = LspClient.StartInside();
        string name = TestPipe.NewName();
        using StringWriter log = new();
        Task channel = SourceChannel.RunAsync(name, null!, log, CancellationToken.None);
        await using (NamedPipeClientStream pipe = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await pipe.ConnectAsync(20_000);
        }

        await channel.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.AreEqual(string.Empty, log.ToString());
    }

    [TestMethod]
    [DataRow("pt-BR", "Renomear")]
    [DataRow("pt", "Rename")]
    [DataRow("fr", "Rename")]
    public void TextsFollowTheClient(string locale, string expected)
    {
        client = LspClient.StartInside();
        Assert.AreEqual(expected, EditorTexts.For(locale).Get("Rename"));
        Assert.AreEqual(EditorTexts.For(null).Get("Rename"), EditorTexts.For("not a language").Get("Rename"));
    }

    [TestMethod]
    public void EveryTextIsTranslated()
    {
        client = LspClient.StartInside();
        string[] names = [.. Keys("en")];
        CollectionAssert.AreEqual(names, Keys("pt-BR"));
        foreach (RenameRefusal refusal in Enum.GetValues<RenameRefusal>().Where(item => item != RenameRefusal.None))
        {
            CollectionAssert.Contains(names, "Refusal" + refusal);
        }

        static string[] Keys(string locale) =>
        [
            .. EditorTexts.Manager.GetResourceSet(
                    locale == "en" ? System.Globalization.CultureInfo.InvariantCulture : System.Globalization.CultureInfo.GetCultureInfo(locale), true, false)!
                .Cast<System.Collections.DictionaryEntry>().Select(entry => (string)entry.Key).Order(StringComparer.Ordinal),
        ];
    }

    private static string[] Places(JsonNode answer) => [.. answer["result"]!.AsArray().Select(item =>
    {
        JsonNode range = item!["range"]!;
        return $"{item["uri"]} {range["start"]!["line"]}:{range["start"]!["character"]}-{range["end"]!["line"]}:{range["end"]!["character"]}";
    })];

    private static string TitleOf(JsonNode? action) => action!["title"]!.GetValue<string>();

    private static string ErrorOf(JsonNode answer)
    {
        Assert.AreEqual(EditingTarget.RequestFailed, answer["error"]!["code"]!.GetValue<int>());
        return answer["error"]!["message"]!.GetValue<string>();
    }

    /// <summary>Applies the only insertion of the edit.</summary>
    private static string Apply(JsonNode edit, string text)
    {
        JsonNode item = edit["documentChanges"]!.AsArray().Single()!["edits"]!.AsArray().Single()!;
        JsonNode start = item["range"]!["start"]!;
        Assert.AreEqual(start.ToJsonString(), item["range"]!["end"]!.ToJsonString());
        return text.Insert(
            EditorProject.OffsetOf(text, new(start["line"]!.GetValue<int>(), start["character"]!.GetValue<int>())), item["newText"]!.GetValue<string>());
    }

    private async Task StartAsync(bool isReal, string? locale = "en")
    {
        client = isReal ? LspClient.StartProcess() : LspClient.StartInside();
        await client.InitializeAsync(locale: locale);
    }

    private async Task<string> OpenAsync(string name, string text, int version = 1)
    {
        string path = project.Write(name, text);
        await client.OpenAsync(path, text, version);
        return path;
    }

    private Task<JsonNode> ReferencesAsync(string path, int line, object? context) => client.RequestAsync(
        "textDocument/references", new { textDocument = new { uri = LspClient.UriOf(path) }, position = new { line, character = 10 }, context });

    private async Task<JsonArray> ActionsAsync(string path, int line, string? only = null)
    {
        var place = new { line, character = 4 };
        object context = only is null ? new { diagnostics = Array.Empty<object>() } : new { diagnostics = Array.Empty<object>(), only = new[] { only } };
        JsonNode answer = await client.RequestAsync(
            "textDocument/codeAction", new { textDocument = new { uri = LspClient.UriOf(path) }, range = new { start = place, end = place }, context });
        return answer["result"]!.AsArray();
    }

    private Task<(int Id, Task<JsonNode> Answer)> ExecuteAsync(JsonNode action) => client.BeginAsync(
        "workspace/executeCommand",
        new { command = action["command"]!["command"], arguments = action["command"]!["arguments"] });

    /// <summary>Runs the command of an action and accepts its edit. Returns the request of the server.</summary>
    private async Task<JsonNode> AcceptAsync(JsonNode action)
    {
        (_, Task<JsonNode> answer) = await ExecuteAsync(action);
        JsonNode request = await client.MessageAsync("workspace/applyEdit");
        await client.AnswerAsync(request, new { applied = true });
        Assert.IsTrue((await answer).AsObject().ContainsKey("result"));
        return request;
    }

    private Task<(int Id, Task<JsonNode> Answer)> BeginRenameAsync(string path, int line, string newName) => client.BeginAsync(
        "textDocument/rename", new { textDocument = new { uri = LspClient.UriOf(path) }, position = new { line, character = 10 }, newName });

    /// <summary>Closes a file. The answer to the next request shows that the server closed it too, because an answer can overtake a notification.</summary>
    private async Task CloseAsync(string path)
    {
        await client.NotifyAsync("textDocument/didClose", path);
        await client.RequestAsync("textDocument/prepareRename", path, 3, 5);
    }

    private async Task<JsonNode> RenameAsync(string path, string newName, string? button, Action? meanwhile = null)
    {
        (_, Task<JsonNode> answer) = await BeginRenameAsync(path, 3, newName);
        JsonNode question = await client.MessageAsync("window/showMessageRequest");
        StringAssert.Contains(question["params"]!["message"]!.GetValue<string>(), "S.cs\nAudit.feature");
        meanwhile?.Invoke();
        await client.AnswerAsync(question, button is null ? null : new { title = button });
        return await answer;
    }
}
