using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Host.Lsp;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host;

/// <summary>Selects the mode. Logs go to the error stream because the LSP mode owns the output stream.</summary>
internal sealed class HostApplication(Stream input, Stream output, TextWriter log)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Long enough to not validate every key, and short enough to look immediate.</summary>
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(300);

    public static string Version { get; } = typeof(HostApplication).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        if (!HostOptions.TryParse(args, out HostOptions? options))
        {
            await log.WriteLineAsync(HostOptions.Usage).ConfigureAwait(false);
            return ExitCodes.InvalidArguments;
        }

        if (options.Mode == ProtocolInfo.LspMode)
        {
            return await LspServer.RunAsync(input, output, log, options, TypingPause, cancellationToken).ConfigureAwait(false);
        }

        Handshake handshake = new(Version, Environment.Version.ToString());
        ApiServer server = new(handshake, new ParentProcess(options.ParentProcessId), ConnectTimeout, log);
        return await server.RunAsync(options.PipeName, cancellationToken).ConfigureAwait(false);
    }
}
