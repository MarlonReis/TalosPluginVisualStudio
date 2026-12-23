using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.VisualStudio.Hosting;

namespace TalosStep.VisualStudio.Tests;

[TestClass]
public sealed class DotnetTests
{
    private static readonly string Root = Path.GetPathRoot(Path.GetTempPath())!;

    [TestMethod]
    [DataRow(null, false)]
    [DataRow("", false)]
    [DataRow("Microsoft.NETCore.App 8.0.34 [/x]", false)]
    [DataRow("Microsoft.AspNetCore.App 10.0.0 [/x]", false)]
    [DataRow("Microsoft.NETCore.App 100.0.0 [/x]", false)]
    [DataRow("Microsoft.NETCore.App 8.0.34 [/x]\r\nMicrosoft.NETCore.App 10.0.15 [/x]\r\n", true)]
    public void RuntimeIsDetected(string? listing, bool expected) =>
        Assert.AreEqual(expected, DotnetRuntime.IsInstalled(listing));

    [TestMethod]
    public void FindIgnoresRelativeFolders()
    {
        string safe = Path.Combine(Root, "safe");
        string search = string.Join(Path.PathSeparator, ".", "tools", $"\"{safe}\"");

        Assert.AreEqual(Path.Combine(safe, "dotnet"), DotnetCommand.Find(search, Root, "dotnet", _ => true));
    }

    [TestMethod]
    public void FindFallsBackToDefaultFolder() =>
        Assert.AreEqual(
            Path.Combine(Root, "dotnet", "dotnet"),
            DotnetCommand.Find(null, Root, "dotnet", _ => true));

    [TestMethod]
    public void FindReturnsNullWhenMissing() =>
        Assert.IsNull(DotnetCommand.Find(Root, Root, "dotnet", _ => false));

    [TestMethod]
    public async Task ReadReturnsOutput()
    {
        string? output = await DotnetCommand.Installed().ReadAsync(["--list-runtimes"], null, CancellationToken.None);

        Assert.IsTrue(DotnetRuntime.IsInstalled(output));
    }

    [TestMethod]
    public async Task ReadReturnsNullOnFailure()
    {
        Assert.IsNull(await DotnetCommand.Installed().ReadAsync(["missing.dll"], Root, CancellationToken.None));
        Assert.IsNull(await new DotnetCommand(null).ReadAsync([], null, CancellationToken.None));
    }

    [TestMethod]
    public async Task ReadCanBeCanceled()
    {
        using CancellationTokenSource source = new();
        // The LSP mode waits for input, so only the cancellation can end it.
        Task<string?> read = DotnetCommand.Installed().ReadAsync([HostProcessTests.HostAssembly, "lsp"], null, source.Token);

        source.CancelAfter(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAsync<OperationCanceledException>(() => read);
    }
}
