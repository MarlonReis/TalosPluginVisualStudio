using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using EnvDTE80;
using EnvDTE90;
using Microsoft.ServiceHub.Framework;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Shell;

namespace TalosStep.VisualStudio.InProc;

/// <inheritdoc cref="IRunBridge"/>
[VisualStudioContribution]
internal sealed class RunBridge : IRunBridge
{
    /// <summary>The engine for .NET Core and .NET 5 or later. An ID does not change with the language of Visual Studio.</summary>
    private const string ManagedEngine = "{2E36F1D4-B23C-435D-AB41-18E608940038}";

    /// <summary>The clock of the system can round the time in another way when another process reads it.</summary>
    private static readonly TimeSpan SameTime = TimeSpan.FromMilliseconds(10);

    [VisualStudioContribution]
    public static BrokeredServiceConfiguration BrokeredServiceConfiguration => new(
        IRunBridge.Configuration.ServiceName,
        IRunBridge.Configuration.ServiceVersion,
        typeof(RunBridge))
    {
        // Visual Studio refuses the other process of the extension without Public.
        ServiceAudience = BrokeredServiceAudience.Local | BrokeredServiceAudience.Public,
    };

    /// <inheritdoc/>
    public async Task<bool> AttachAsync(int processId, DateTime startedUtc, string name, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (!IsSame(processId, startedUtc, name)
            || await AsyncServiceProvider.GlobalProvider.GetServiceAsync(typeof(EnvDTE.DTE)) is not DTE2 { Debugger: Debugger3 debugger })
        {
            return false;
        }

        try
        {
            Process3? process = debugger.LocalProcesses.OfType<Process3>().FirstOrDefault(item => Is(item, processId));
            process?.Attach2(ManagedEngine);
            return process is not null;
        }
        catch (COMException)
        {
            // Another debugger has the process, or it ended.
            return false;
        }

        static bool Is(Process3 item, int id)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return item.ProcessID == id;
        }
    }

    /// <inheritdoc/>
    public Task SetMarksAsync(string path, RunMark[] marks, CancellationToken cancellationToken)
    {
        MarginBoard.Set(path, marks);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<RunClick> WaitForClickAsync(CancellationToken cancellationToken) => MarginBoard.WaitForClickAsync(cancellationToken);

    private static bool IsSame(int processId, DateTime startedUtc, string name)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return string.Equals(process.ProcessName, name, StringComparison.OrdinalIgnoreCase)
                && (process.StartTime.ToUniversalTime() - startedUtc.ToUniversalTime()).Duration() < SameTime;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
