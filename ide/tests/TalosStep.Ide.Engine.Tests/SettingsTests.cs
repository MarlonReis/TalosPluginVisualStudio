using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Settings;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Covers the settings editor: where a value comes from, whether the framework accepts it, and how it is written.</summary>
[TestClass]
public sealed class SettingsTests
{
    private readonly EditorProject project = new();
    private readonly Dictionary<string, string> variables = [];

    public TestContext TestContext { get; set; } = null!;

    private string FilePath => project.Folder.PathOf("P/talosstep.json");

    private SettingsEditor Editor => new(
        async (path, cancellationToken) => path.Contains("Alone", StringComparison.Ordinal) ? null
            : await AnalysisWorkspace.CreateDefault().ReadAsync(project.ProjectFile, cancellationToken) with { IsPartial = false },
        name => variables.GetValueOrDefault(name));

    [TestCleanup]
    public void Cleanup() => project.Dispose();

    [TestMethod]
    public async Task WithoutAFile_EveryValueIsTheDefaultOfTheFramework()
    {
        SettingsResult result = await ReadAsync();

        Assert.IsNull(result.Text);
        Assert.HasCount(14, result.Settings);
        Assert.IsTrue(result.Settings.All(setting => setting.Origin == SettingOrigin.Default && setting.Value == setting.Default));
        Assert.AreEqual("10000", Find(result, "stepTimeoutMs").Value);
        Assert.AreEqual(86_400_000, Find(result, "stepTimeoutMs").Maximum);
        Assert.AreEqual("TALOSSTEP_STEP_TIMEOUT_MS", Find(result, "stepTimeoutMs").Variable);
        CollectionAssert.AreEqual(new[] { "Off", "OnFailure", "Always" }, Find(result, "video").Choices.ToArray());
        Assert.AreEqual(project.Folder.PathOf("P/artifacts/evidence"), Find(result, "evidenceDirectory").Value);
        CollectionAssert.AreEqual(
            new[] { "application", "mainWindow" },
            result.Settings.Where(setting => setting.Problem == SettingProblem.Missing).Select(setting => setting.Name).ToArray());
        Assert.IsFalse(result.IsCodePartial || result.HasComments);
    }

    [TestMethod]
    public async Task TheFourSourcesWinInTheOrderOfTheFramework()
    {
        project.Write("talosstep.json", """{ "StepTimeoutMs": 1, "openTimeoutMs": 2, "pollMs": 3, "mainWindow": "File" }""");
        variables["TALOSSTEP_OPEN_TIMEOUT_MS"] = "20";
        variables["TALOSSTEP_POLL_MS"] = "30";
        project.Write("Suite.cs", """
            using System;
            using TalosStep;
            class S
            {
                const int Pause = 40;
                Suite A() => Talos.Configure().PollEvery(TimeSpan.FromMilliseconds(Pause)).Build();
            }
            """);

        SettingsResult result = await ReadAsync();

        AssertSetting(result, "attemptTimeoutMs", SettingOrigin.Default, "120000");
        AssertSetting(result, "stepTimeoutMs", SettingOrigin.File, "1");
        AssertSetting(result, "openTimeoutMs", SettingOrigin.Variable, "20");
        AssertSetting(result, "pollMs", SettingOrigin.Code, "40");
        AssertSetting(result, "mainWindow", SettingOrigin.File, "File");
        Assert.AreEqual("3", Find(result, "pollMs").FileValue);
        Assert.AreEqual((6, 36), (Find(result, "pollMs").Places.Single().Line, Find(result, "pollMs").Places.Single().Column));
    }

    [TestMethod]
    public async Task EveryFluentMethodWithAConstantGivesItsValue()
    {
        project.Write("Suite.cs", """
            using System;
            using TalosStep;
            class S
            {
                Suite A() => Talos.Configure().Application("app").MainWindow("Main").ReadyWhen("#ok")
                    .OpenTimeout(TimeSpan.FromSeconds(1.5)).StepTimeout(TimeSpan.FromMinutes(2)).AttemptTimeout(TimeSpan.FromHours(1))
                    .Evidence(e => e.ScreenshotOnFailure(true).AlwaysRecordVideo().Directory("out").Required(false)
                        .FramesPerSecond(5).QueueCapacity(6).FinalizeWithin(TimeSpan.FromDays(1))).Build();
            }
            """);

        SettingsResult result = await ReadAsync();

        CollectionAssert.AreEqual(
            new[] { "app", "Main", "#ok", "1500", "120000", "3600000", "150", "true", "Always", "false", "out", "5", "6", "86400000" },
            result.Settings.Select(setting => setting.Value).ToArray());
        Assert.AreEqual(SettingProblem.NotAnExecutable, Find(result, "application").Problem);
        Assert.AreEqual(SettingProblem.NotAbsolute, Find(result, "evidenceDirectory").Problem);
    }

    [TestMethod]
    [DataRow("a.StepTimeout(limit)")] // A parameter.
    [DataRow("a.StepTimeout(TimeSpan.FromSeconds(limit.TotalSeconds))")] // An amount that is not constant.
    [DataRow("a.StepTimeout(new TimeSpan(5))")] // Another way to create a time.
    [DataRow("a.StepTimeout(Mine.FromSeconds(5))")] // A method with a known name in another type.
    [DataRow("a.StepTimeout(Nothing.FromSeconds(5))")] // A type that does not exist.
    [DataRow("a.StepTimeout(Mine.Other(5))")] // Another method.
    [DataRow("a.StepTimeout(TimeSpan.FromSeconds(5)).StepTimeout(TimeSpan.FromSeconds(6))")] // Two values.
    public async Task AValueThatDependsOnTheRunIsNotInvented(string call)
    {
        project.Write("Suite.cs", $$"""
            using System;
            using TalosStep;
            class S { void A(SuiteBuilder a, TimeSpan limit) { {{call}}; } }
            static class Mine { static void B() { B(); Missing.StepTimeout(1); } public static TimeSpan FromSeconds(int x) => default; public static TimeSpan Other(int x) => default; }
            """);

        SettingInfo setting = Find(await ReadAsync(), "stepTimeoutMs");

        Assert.AreEqual((SettingOrigin.SetInCode, null, SettingProblem.None), (setting.Origin, setting.Value, setting.Problem));
        Assert.AreEqual(3, setting.Places[0].Line);
    }

    [TestMethod]
    public async Task ACallInABranchIsSetInCode()
    {
        project.Write("Suite.cs", """
            using TalosStep;
            class S { void A(EvidenceBuilder a, bool b) { if (b) { a.DisableVideo(); } } void B(Other a) { a.VideoOnFailure(); a.Unknown().StepTimeout(1); } }
            class Other { public void VideoOnFailure() { } }
            namespace Mine { class Talos { public void Application(string a) { } void X() { this.Application("x"); } } }
            """);

        SettingsResult result = await ReadAsync();

        AssertSetting(result, "video", SettingOrigin.SetInCode, null);
        AssertSetting(result, "stepTimeoutMs", SettingOrigin.Default, "10000");
        AssertSetting(result, "application", SettingOrigin.Default, null);
    }

    [TestMethod]
    public async Task AReadableVariableAndCodeWithoutAConstantHaveNoProblem()
    {
        project.Write("talosstep.json", """{ "pollMs": 201 }""");
        variables["TALOSSTEP_OPEN_TIMEOUT_MS"] = "20";
        project.Write("Suite.cs", """
            using System;
            using TalosStep;
            class S
            {
                Suite A() => Talos.Configure().PollEvery(TimeSpan.FromMilliseconds(Environment.TickCount)).Build();
            }
            """);

        SettingsResult result = await ReadAsync();

        Assert.AreEqual((SettingOrigin.Variable, SettingProblem.None), (Find(result, "openTimeoutMs").Origin, Find(result, "openTimeoutMs").Problem));
        Assert.AreEqual((SettingOrigin.SetInCode, SettingProblem.None), (Find(result, "pollMs").Origin, Find(result, "pollMs").Problem));
    }

    [TestMethod]
    public async Task EachWrongValueIsShownWithItsOwnReason()
    {
        project.Write("talosstep.json", """{ "stepTimeoutMs": "x", "pollMs": 201, "video": 1, "mainWindow": " ", "application": "app.exe", "other": [1, {"a": 2}], "framesPerSecond": 0 }""");
        variables["TALOSSTEP_STEP_TIMEOUT_MS"] = "7";
        variables["TALOSSTEP_QUEUE_CAPACITY"] = "many";
        variables["TALOSSTEP_EVIDENCE_REQUIRED"] = "perhaps";

        SettingsResult result = await ReadAsync();

        Assert.AreEqual(SettingProblem.WrongType, Find(result, "stepTimeoutMs").Problem);
        Assert.AreEqual(SettingProblem.OutOfRange, Find(result, "pollMs").Problem);
        Assert.AreEqual(SettingProblem.WrongType, Find(result, "video").Problem);
        Assert.AreEqual(SettingProblem.NotAnExecutable, Find(result, "application").Problem);
        Assert.AreEqual(SettingProblem.OutOfRange, Find(result, "framesPerSecond").Problem);
        Assert.AreEqual(SettingProblem.Missing, Find(result, "mainWindow").Problem);
        Assert.AreEqual(SettingProblem.UnreadableVariable, Find(result, "queueCapacity").Problem);
        Assert.AreEqual(SettingProblem.UnreadableVariable, Find(result, "evidenceRequired").Problem);
        CollectionAssert.AreEqual(new[] { "other" }, result.UnknownKeys.ToArray());
        Assert.IsNull(result.Mistake);
    }

    [TestMethod]
    [DataRow("{\n  \"é\": x }", 2, 8, false)]
    [DataRow("{ // note\n \"pollMs\": 5 }", 1, 3, true)]
    [DataRow("{ \"pollMs\": 5, }", 1, 16, false)]
    [DataRow("[1, 2]", 1, 1, false)]
    [DataRow("", 1, 1, false)]
    public async Task AMistakeShowsItsPlaceAndComments(string text, int line, int column, bool hasComments)
    {
        project.Write("talosstep.json", text);

        SettingsResult result = await ReadAsync();

        Assert.AreEqual(new JsonProblem(line, column), result.Mistake);
        Assert.AreEqual(hasComments, result.HasComments);
        Assert.HasCount(14, result.Settings);
    }

    [TestMethod]
    public async Task AValueChangesInAFileWithATrailingComma()
    {
        const string text = "{ \"pollMs\": 5, }";
        project.Write("talosstep.json", text);

        SaveSettingsResult saved = await SaveAsync(text, false, new SettingChange("pollMs", "7"));

        Assert.AreEqual(SaveStatus.Saved, saved.Status);
        Assert.AreEqual("{ \"pollMs\": 7, }", File.ReadAllText(FilePath));
    }

    [TestMethod]
    public async Task AFileOutsideAProjectSaysThatCodeIsMissing()
    {
        string path = project.Folder.Write("Alone/talosstep.json", "{}");

        SettingsResult result = await Editor.ReadAsync(path, TestContext.CancellationToken);

        Assert.IsTrue(result.IsCodePartial);
        Assert.AreEqual(project.Folder.PathOf("Alone/artifacts/evidence"), Find(result, "evidenceDirectory").Value);
    }

    [TestMethod]
    [DataRow("stepTimeoutMs", "0", "1", "86400000", "86400001")]
    [DataRow("openTimeoutMs", "0", "1", "86400000", "86400001")]
    [DataRow("attemptTimeoutMs", "0", "1", "86400000", "86400001")]
    [DataRow("finalizationTimeoutMs", "0", "1", "86400000", "86400001")]
    [DataRow("pollMs", "0", "1", "200", "201")]
    [DataRow("framesPerSecond", "0", "1", "30", "31")]
    [DataRow("queueCapacity", "0", "1", "64", "65")]
    public async Task ALimitIsAcceptedInsideAndRefusedOutside(string name, string below, string first, string last, string above)
    {
        foreach ((string value, SaveStatus expected) in new[]
        {
            (below, SaveStatus.InvalidValue), (first, SaveStatus.Saved), (last, SaveStatus.Saved), (above, SaveStatus.InvalidValue), ("x", SaveStatus.InvalidValue),
        })
        {
            SaveSettingsResult result = await SaveAsync(acceptOthers: true, new SettingChange(name, value));

            Assert.AreEqual(expected, result.Status, value);
            Assert.AreEqual(expected == SaveStatus.Saved ? null : name, result.Setting);
        }

        AssertSetting(await ReadAsync(), name, SettingOrigin.File, last);
    }

    [TestMethod]
    [DataRow("evidenceRequired", "yes")]
    [DataRow("video", "Sometimes")]
    [DataRow("nothing", "1")]
    public async Task AValueThatTheFrameworkRefusesIsNotWritten(string name, string value)
    {
        SaveSettingsResult result = await SaveAsync(false, new SettingChange("pollMs", "5"), new SettingChange(name, value));

        Assert.AreEqual(new SaveSettingsResult(SaveStatus.InvalidValue, name), result);
        Assert.IsFalse(File.Exists(FilePath));
    }

    [TestMethod]
    [DataRow("{\r\n\t\"pollMs\": 5, // slow\r\n\t\"video\" :\"Off\"\r\n}\r\n", "{\r\n\t\"pollMs\": 7, // slow\r\n\t\"video\" :\"Off\",\r\n\t\"mainWindow\": \"Folha é \\\"x\\\"\"\r\n}\r\n")]
    [DataRow("{\"pollMs\":5}", "{\"pollMs\":7, \"mainWindow\": \"Folha é \\\"x\\\"\"}")]
    [DataRow("{}", "{\n  \"mainWindow\": \"Folha é \\\"x\\\"\",\n  \"pollMs\": 7\n}")]
    [DataRow("  ", "{\n  \"mainWindow\": \"Folha é \\\"x\\\"\",\n  \"pollMs\": 7\n}\n")]
    public async Task SavingChangesOnlyTheValues(string before, string after)
    {
        project.Write("talosstep.json", before);

        SaveSettingsResult result = await SaveAsync(
            before, false, new SettingChange("mainWindow", "Folha é \"x\""), new SettingChange("pollMs", "7"));

        Assert.AreEqual(SaveStatus.Saved, result.Status);
        Assert.AreEqual(after, File.ReadAllText(FilePath));
    }

    [TestMethod]
    [DataRow("{\n  \"a\": 1,\n  \"pollMs\": 2,\n  \"b\": 3\n}", "{\n  \"a\": 1,\n  \"b\": 3\n}")]
    [DataRow("{\n  \"a\": 1,\n  \"pollMs\": 2\n}", "{\n  \"a\": 1\n}")]
    [DataRow("{\"pollMs\": 2}", "{}")]
    [DataRow("{\"a\": 2}", "{\"a\": 2}")]
    public async Task AnEmptyValueRemovesTheKey(string before, string after)
    {
        project.Write("talosstep.json", before);

        await SaveAsync(before, false, new SettingChange("pollMs", null));

        Assert.AreEqual(after, File.ReadAllText(FilePath));
    }

    [TestMethod]
    public async Task AChangeOfAnotherProgramNeedsAnAnswer()
    {
        project.Write("talosstep.json", """{ "pollMs": 9 }""");

        SaveSettingsResult refused = await SaveAsync("""{ "pollMs": 5 }""", false, new SettingChange("stepTimeoutMs", "8"));
        string kept = File.ReadAllText(FilePath);
        SaveSettingsResult accepted = await SaveAsync("""{ "pollMs": 5 }""", true, new SettingChange("stepTimeoutMs", "8"));

        Assert.AreEqual(SaveStatus.ChangedOutside, refused.Status);
        Assert.AreEqual("""{ "pollMs": 9 }""", kept);
        Assert.AreEqual(SaveStatus.Saved, accepted.Status);
        Assert.AreEqual("""{ "pollMs": 9, "stepTimeoutMs": 8 }""", File.ReadAllText(FilePath));
    }

    [TestMethod]
    [DataRow("{ \"a\": ")]
    [DataRow("[]")]
    public async Task ABrokenFileIsNotChanged(string text)
    {
        project.Write("talosstep.json", text);

        Assert.AreEqual(SaveStatus.Malformed, (await SaveAsync(text, false, new SettingChange("pollMs", "7"))).Status);
        Assert.AreEqual(text, File.ReadAllText(FilePath));
    }

    [TestMethod]
    public async Task ANewFileHasNoMarkAtTheStart()
    {
        File.Delete(FilePath);

        await SaveAsync(true, new SettingChange("pollMs", "7"));

        Assert.AreEqual((byte)'{', File.ReadAllBytes(FilePath)[0]);
    }

    [TestMethod]
    public async Task TheMarkAtTheStartStays()
    {
        File.WriteAllText(FilePath, "{}", new UTF8Encoding(true));

        await SaveAsync("{}", false, new SettingChange("evidenceRequired", "false"));

        CollectionAssert.AreEqual(Encoding.UTF8.Preamble.ToArray(), File.ReadAllBytes(FilePath).Take(3).ToArray());
        AssertSetting(await ReadAsync(), "evidenceRequired", SettingOrigin.File, "false");
    }

    [TestMethod]
    public async Task AFileThatIsNotTextIsUnavailable()
    {
        File.WriteAllBytes(FilePath, [0xFF, 0xFE, 0x00]);

        Assert.AreEqual(SaveStatus.Unavailable, (await SaveAsync(true, new SettingChange("pollMs", "7"))).Status);
        EngineException exception = await Assert.ThrowsAsync<EngineException>(ReadAsync);
        Assert.AreEqual(ProtocolErrorCodes.InvalidDocument, exception.ErrorCode);
    }

    [TestMethod]
    public async Task AFileThatCannotBeWrittenIsUnavailable()
    {
        project.Write("talosstep.json", "{}");
        File.SetAttributes(FilePath, FileAttributes.ReadOnly);

        SaveSettingsResult result = await SaveAsync("{}", false, new SettingChange("pollMs", "7"));
        File.SetAttributes(FilePath, FileAttributes.Normal);

        Assert.AreEqual(SaveStatus.Unavailable, result.Status);
    }

    [TestMethod]
    [DataRow("talosstep.json")]
    [DataRow("other.json")]
    public async Task OnlyASettingsFileWithAnAbsolutePathIsAccepted(string name)
    {
        string path = name == "other.json" ? project.Folder.PathOf(name) : name;

        await Assert.ThrowsAsync<EngineException>(() => Editor.ReadAsync(path, TestContext.CancellationToken));
        Assert.ThrowsExactly<EngineException>(
            () => { _ = Editor.SaveAsync(new SaveSettingsRequest { Path = path, Changes = [] }, TestContext.CancellationToken); });
    }

    [TestMethod]
    public void TheSchemaFollowsTheRulesAndIsTheShippedFile()
    {
        string schema = SettingsSchema.Create();
        using JsonDocument document = JsonDocument.Parse(schema);
        JsonElement properties = document.RootElement.GetProperty("properties");

        Assert.AreEqual(14, properties.EnumerateObject().Count());
        Assert.AreEqual(200, properties.GetProperty("pollMs").GetProperty("maximum").GetInt32());
        Assert.AreEqual(3, properties.GetProperty("video").GetProperty("enum").GetArrayLength());
        Assert.IsTrue(properties.GetProperty("evidenceRequired").GetProperty("default").GetBoolean());

        string shipped = Path.Combine(TestFolder.InProc, "Schemas", "talosstep.schema.json");
        if (Environment.GetEnvironmentVariable("TALOSSTEP_WRITE_SCHEMA") == "1")
        {
            File.WriteAllText(shipped, schema);
        }

        Assert.AreEqual(schema, File.ReadAllText(shipped).ReplaceLineEndings("\n"));
    }

    [TestMethod]
    public async Task ReadingTheCodeCanBeCanceled()
    {
        using EditorProject project = new();
        project.Write("A.cs", "class A { void B() { B(); } }");
        ProjectSnapshot snapshot = await project.ReadAsync(TestContext.CancellationToken);

        Assert.ThrowsExactly<OperationCanceledException>(() => CodeSettings.Read(snapshot.Sources, new CancellationToken(canceled: true)));
    }

    [TestMethod]
    public void OnlyAnObjectHasEntries()
    {
        SettingsJson list = SettingsJson.Parse("[1, {\"video\": \"Off\"}]");

        Assert.IsFalse(list.CanEdit);
        Assert.IsEmpty(list.Entries);
    }

    private static SettingInfo Find(SettingsResult result, string name) => result.Settings.Single(setting => setting.Name == name);

    private static void AssertSetting(SettingsResult result, string name, SettingOrigin origin, string? value)
    {
        SettingInfo setting = Find(result, name);
        Assert.AreEqual((origin, value), (setting.Origin, setting.Value), name);
    }

    private Task<SettingsResult> ReadAsync() => Editor.ReadAsync(FilePath, TestContext.CancellationToken);

    private Task<SaveSettingsResult> SaveAsync(bool acceptOthers, params SettingChange[] changes) => SaveAsync(null, acceptOthers, changes);

    private Task<SaveSettingsResult> SaveAsync(string? known, bool acceptOthers, params SettingChange[] changes) => Editor.SaveAsync(
        new SaveSettingsRequest { Path = FilePath, KnownText = known, AcceptOtherChanges = acceptOthers, Changes = changes }, TestContext.CancellationToken);
}
