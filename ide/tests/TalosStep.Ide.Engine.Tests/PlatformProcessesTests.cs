using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Platform;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>The calls that each system has in its own way. The pipeline runs these tests on Windows, Linux and macOS.</summary>
[TestClass]
public sealed partial class PlatformProcessesTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void TheTableHasTheParentOfAProcess()
    {
        using Process child = Open();
        try
        {
            Assert.AreEqual(Environment.ProcessId, PlatformProcesses.Read().Single(item => item.Id == child.Id).Parent);
        }
        finally
        {
            child.Kill();
        }
    }

    [TestMethod]
    [OSCondition(ConditionMode.Exclude, OperatingSystems.Windows)]
    public void OtherSystemsNeedNoGroupAndNoJob()
    {
        using Process self = Process.GetCurrentProcess();
        Assert.AreEqual(0, PlatformProcesses.Guard(self));
        PlatformProcesses.Release(0);
        PlatformProcesses.Separate(new ProcessStartInfo());
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    [SupportedOSPlatform("windows")]
    public async Task CtrlBreakReachesTheGroupOfAHiddenConsole()
    {
        ProcessStartInfo start = new();
        PlatformProcesses.Separate(start);
        Assert.IsTrue(start.CreateNewProcessGroup);

        using Process child = Open();
        await InterruptAsync(child);
        await child.WaitForExitAsync(TestContext.CancellationToken);
        Assert.AreNotEqual(0, child.ExitCode);

        // It ended, so it has no console any more.
        Assert.IsFalse(WindowsProcesses.Interrupt(child.Id));

        using Process other = Open();
        while (!other.HasExited)
        {
            PlatformProcesses.Interrupt(other.Id, []);
            await Task.Delay(50, TestContext.CancellationToken);
        }

        await other.WaitForExitAsync(TestContext.CancellationToken);
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    [SupportedOSPlatform("windows")]
    public async Task AJobEndsItsProcessesOnlyWithoutANormalEnd()
    {
        using Process kept = Open();
        nint released = PlatformProcesses.Guard(kept);
        Assert.AreNotEqual(0, released);
        PlatformProcesses.Release(released);
        Assert.IsFalse(CloseHandle(released), "The job is closed.");

        using Process lost = Open();
        Assert.IsTrue(CloseHandle(PlatformProcesses.Guard(lost)));
        await lost.WaitForExitAsync(TestContext.CancellationToken);
        Assert.IsFalse(kept.HasExited);
        kept.Kill();
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    [SupportedOSPlatform("windows")]
    public void ARefusedCallIsReported()
    {
        // No process has this handle, so it cannot join the job.
        Assert.AreEqual(0, WindowsProcesses.Guard(0));
        WindowsProcesses.Check(true);
        Assert.ThrowsExactly<Win32Exception>(() => WindowsProcesses.Check(false));
    }

    /// <summary>Windows gives the console to a program a moment after it starts.</summary>
    [SupportedOSPlatform("windows")]
    private async Task InterruptAsync(Process child)
    {
        while (!WindowsProcesses.Interrupt(child.Id))
        {
            Assert.IsFalse(child.HasExited);
            await Task.Delay(50, TestContext.CancellationToken);
        }
    }

    /// <summary>A program that waits for its input and has its own group and hidden console.</summary>
    private static Process Open()
    {
        ProcessStartInfo start = new(OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "sort.exe") : "/bin/cat")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        PlatformProcesses.Separate(start);
        return Process.Start(start)!;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
