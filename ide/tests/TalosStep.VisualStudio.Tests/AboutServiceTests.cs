using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.About;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Tests;

[TestClass]
public sealed class AboutServiceTests
{
    private static readonly SolutionInfo WithTalosStep = new(Path.Combine(Path.GetTempPath(), "app.slnx"), ["TalosStep.Core"]);

    [TestInitialize]
    public void UseEnglish() => CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");

    [TestMethod]
    public async Task AllVersionsAreShown()
    {
        FakeHost host = Healthy();

        PromptContent content = await Create(host, WithTalosStep).DescribeAsync(CancellationToken.None);

        string[] expected =
            ["Extension: 0.1.0.0", "Helper process: 1.0.0 (.NET 10.0.1)", "Visual Studio: 17.14.9", ".NET SDK: 10.0.404"];
        CollectionAssert.AreEqual(expected, content.Text.Split(Environment.NewLine));
        Assert.IsFalse(content.CanRestart);
    }

    [TestMethod]
    public async Task SolutionWithoutTalosStepStartsNothing()
    {
        FakeHost host = Healthy();
        AboutService service = Create(host, new SolutionInfo("/a/app.slnx", ["Reqnroll"]));

        PromptContent content = await service.DescribeAsync(CancellationToken.None);
        await service.RestartAsync(CancellationToken.None);

        Assert.AreEqual(0, host.Connections + host.Restarts);
        StringAssert.Contains(content.Text, Strings.HelperNotNeeded);
        Assert.IsFalse(content.CanRestart);
    }

    /// <summary>With "paths", "dotnet --version" runs a program from the folder of the solution.</summary>
    [TestMethod]
    [DataRow("""{ "sdk": { "version": "10.0.100" } }""", "10.0.404")]
    [DataRow("""{ /* note */ "sdk": { "paths": ["mine"], } }""", null)]
    [DataRow("""{ /* note */ "sdk": { "version": "10.0.100" }, }""", "10.0.404")]
    [DataRow("{ broken", null)]
    [DataRow("[]", null)]
    [DataRow("{}", "10.0.404")]
    public async Task ASolutionCannotChooseTheProgramBehindDotnet(string global, string? expected)
    {
        string root = Directory.CreateTempSubdirectory("talosstep-about-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "global.json"), global);
            string folder = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;

            PromptContent content = await Create(Healthy(), new SolutionInfo(Path.Combine(folder, "app.slnx"), ["TalosStep.Core"])).DescribeAsync(CancellationToken.None);

            StringAssert.EndsWith(content.Text, ".NET SDK: " + (expected ?? Strings.Unknown));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task RestartUsesTheRestartAction()
    {
        FakeHost host = Healthy();

        await Create(host, WithTalosStep).RestartAsync(CancellationToken.None);

        Assert.AreEqual(1, host.Restarts);
    }

    [TestMethod]
    [DataRow((int)HostFailure.RuntimeMissing, ".NET 10")]
    [DataRow((int)HostFailure.IncompatibleProtocol, "Reinstall")]
    [DataRow((int)HostFailure.RestartLimitReached, "Restart TalosStep")]
    [DataRow((int)HostFailure.Rejected, "refused")]
    [DataRow(99, "refused")]
    public async Task FailureBecomesAMessageWithTheRestartAction(int failure, string expected)
    {
        FakeHost host = new(() => throw new HostUnavailableException((HostFailure)failure, "details"));

        PromptContent content = await Create(host, WithTalosStep).DescribeAsync(CancellationToken.None);

        StringAssert.Contains(content.Text, expected);
        Assert.IsTrue(content.CanRestart);
    }

    [TestMethod]
    public async Task UnknownVersionsAreExplicit()
    {
        AboutService service = new(
            Healthy(), new FakeSolutions(WithTalosStep), new FakeDotnet(null, null), _ => Task.FromResult<string?>(null), "1");

        PromptContent content = await service.DescribeAsync(CancellationToken.None);

        Assert.AreEqual(2, content.Text.Split(Strings.Unknown).Length - 1);
    }

    [TestMethod]
    public void PortugueseTranslatesEveryText()
    {
        string[] english = Keys(CultureInfo.InvariantCulture);
        string[] portuguese = Keys(CultureInfo.GetCultureInfo("pt-BR"));

        CollectionAssert.AreEquivalent(english, portuguese);
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("pt-BR");
        Assert.AreEqual("Reiniciar o TalosStep", Strings.RestartAction);
    }

    private static string[] Keys(CultureInfo culture)
    {
        // The manager owns the set, so the test must not dispose it.
        ResourceSet set = Strings.Manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!;
        return [.. set.Cast<DictionaryEntry>().Select(entry => (string)entry.Key)];
    }

    private static FakeHost Healthy() => new(() => Task.FromResult(new InitializeResult
    {
        ProtocolVersion = ProtocolInfo.Version,
        HostVersion = "1.0.0",
        RuntimeVersion = "10.0.1",
    }));

    private static AboutService Create(FakeHost host, SolutionInfo solution) => new(
        host,
        new FakeSolutions(solution),
        new FakeDotnet("/dotnet", "10.0.404\n"),
        _ => Task.FromResult<string?>("17.14.9"),
        "0.1.0.0");
}
