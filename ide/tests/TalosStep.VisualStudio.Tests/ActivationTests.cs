using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.VisualStudio.Activation;

namespace TalosStep.VisualStudio.Tests;

[TestClass]
public sealed class ActivationTests
{
    [TestMethod]
    [DataRow("TalosStep", true)]
    [DataRow("TalosStep.Core", true)]
    [DataRow("talosstep.gherkin", true)]
    [DataRow("/code/src/TalosStep.Core.csproj", true)]
    [DataRow(@"C:\code\TalosStep.Core\TalosStep.Core.csproj", true)]
    [DataRow(@"C:\TalosStep.Demo\Other.csproj", false)]
    [DataRow("TalosStepper", false)]
    [DataRow("Reqnroll", false)]
    [DataRow("", false)]
    public void ReferenceNameIsRecognized(string reference, bool expected) =>
        Assert.AreEqual(expected, SolutionInfo.IsTalosStep(reference));

    [TestMethod]
    public void FolderNeedsAnOpenSolutionAndAReference()
    {
        string path = Path.Combine(Path.GetTempPath(), "app.slnx");

        Assert.AreEqual(Path.GetDirectoryName(path), new SolutionInfo(path, ["TalosStep.Core"]).TalosStepFolder);
        Assert.IsNull(new SolutionInfo(path, ["Reqnroll"]).TalosStepFolder);
        Assert.IsNull(new SolutionInfo(null, ["TalosStep.Core"]).TalosStepFolder);
        Assert.IsNull(SolutionInfo.None.TalosStepFolder);
    }

    [TestMethod]
    public async Task ClosingTheSolutionStopsTheHostOnce()
    {
        FakeHost host = new(() => null!);
        SolutionCloseWatcher watcher = new(host);
        await watcher.OnSolutionChangedAsync(null);
        watcher.Track("/a/app.slnx");
        await watcher.OnSolutionChangedAsync("/a/app.slnx");
        Assert.AreEqual(0, host.Stops);

        await watcher.OnSolutionChangedAsync(null);
        await watcher.OnSolutionChangedAsync(null);

        Assert.AreEqual(1, host.Stops);
    }
}
