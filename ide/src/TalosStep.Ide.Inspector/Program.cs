using System;
using System.Runtime.InteropServices;
using System.Threading;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Host;
using TalosStep.Ide.Host.Inspection;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Inspector;

internal static class Program
{
    private static readonly TimeSpan _connectTimeout = TimeSpan.FromSeconds(30);

    /// <summary>A step of a test polls for much longer, but an application that needs this time for one question hangs.</summary>
    private static readonly TimeSpan _callLimit = TimeSpan.FromSeconds(15);

    [MTAThread]
    internal static int Main(string[] args)
    {
        if (!HostOptions.TryParse(args, out HostOptions? options) || options.Mode != ProtocolInfo.ApiMode)
        {
            Console.Error.WriteLine("Usage: dotnet TalosStep.Ide.Inspector.dll api --pipe <name> --parent-pid <id>");
            return ExitCodes.InvalidArguments;
        }

        // UI Automation, the pointer and the marks must all use physical pixels, on every monitor.
        NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.PerMonitorAwareV2);
        ScreenWorker worker = new();
        using OverlayThread overlay = new();
        WindowsScreen screen = new(worker, overlay);
        Handshake handshake = new(typeof(Program).Assembly.GetName().Version!.ToString(3), RuntimeInformation.FrameworkDescription);

        // The thread of a hung application is a background thread, so it does not keep the process alive.
        return new InspectorServer(handshake, screen, worker, new VideoReader(), new ParentProcess(options.ParentProcessId), _connectTimeout, _callLimit, Console.Error)
            .RunAsync(options.PipeName, CancellationToken.None).GetAwaiter().GetResult();
    }
}
