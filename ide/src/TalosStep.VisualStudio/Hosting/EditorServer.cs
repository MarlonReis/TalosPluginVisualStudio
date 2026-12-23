using System;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Hosting;

/// <summary>What the user chose for the editor.</summary>
/// <param name="IsEnabled">False leaves the feature files to another extension.</param>
/// <param name="TrustedFolders">MSBuild may only evaluate the projects below these folders.</param>
internal sealed record EditorOptions(bool IsEnabled, string TrustedFolders)
{
    /// <summary>Identifiers of the settings that TalosStep.VisualStudio.InProc declares.</summary>
    public const string EnabledSetting = "talosStep.editorEnabled";
    public const string TrustedSetting = "talosStep.trustedFolders";
    public const string LensOnMethodSetting = "talosStep.lensOnMethod";

    public static EditorOptions Default { get; } = new(IsEnabled: true, TrustedFolders: string.Empty);
}

/// <summary>
/// Runs the language server in its own process and tells when it fails. A failure is reported once for each start, although both the
/// process and Visual Studio can notice it.
/// </summary>
internal sealed class EditorServer(HostProgram program, OpenDocuments documents, IExtensionLog log) : IAsyncDisposable
{
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(2);

    private readonly object gate = new();
    private Connection? current;
    private bool isReported;

    /// <summary>Raised with a text for the user.</summary>
    public event Action<string>? Failed;

    /// <summary>Raised when the user asks for a restart of everything.</summary>
    public event Action? RestartRequested;

    public void RequestRestart() => RestartRequested?.Invoke();

    /// <summary>Starts a new process and ends the previous one. Returns null when the editor is off or the process cannot start.</summary>
    public async Task<IDuplexPipe?> StartAsync(EditorOptions options, CancellationToken cancellationToken)
    {
        await StopAsync().ConfigureAwait(false);
        lock (gate)
        {
            isReported = false;
        }

        if (!options.IsEnabled)
        {
            log.Write("The TalosStep editor is off.");
            return null;
        }

        string pipeName = HostPipe.NewName();
        string[] arguments =
        [
            ProtocolInfo.LspMode,
            ProtocolInfo.TrustOption, options.TrustedFolders,
            ProtocolInfo.PipeOption, pipeName,
        ];
        try
        {
            Process process = await program.StartAsync(arguments, usesStreams: true, cancellationToken).ConfigureAwait(false);
            Connection connection = new(process);
            log.Write("The TalosStep editor is running.");
            lock (gate)
            {
                current = connection;
                Watch(connection);
            }

            _ = SendSourcesAsync(pipeName, connection);

            return connection;
        }
        catch (HostUnavailableException exception)
        {
            log.Write(exception.Message);
            Report($"{Strings.HelperLabel}: {Strings.RuntimeMissing}");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            log.Write($"The TalosStep editor did not start: {exception.GetType().Name}.");
            Report(Strings.EditorStopped);
        }

        return null;
    }

    /// <summary>Visual Studio could not use the server.</summary>
    public void ReportFailure() => Report(Strings.EditorStopped);

    public async Task StopAsync()
    {
        Connection? connection;
        lock (gate)
        {
            (connection, current) = (current, null);
        }

        if (connection is not null)
        {
            connection.End();

            // The server ends by itself when its input closes.
            await connection.Output.CompleteAsync().ConfigureAwait(false);
            await ProcessHostSession.EndAsync(connection.Process, ExitTimeout).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task SendSourcesAsync(string pipeName, Connection connection)
    {
        try
        {
            await SourceChannelClient.RunAsync(pipeName, documents, connection.Ended).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The server ended.
        }
        catch (Exception exception)
        {
            // The editor still works with the C# files on disk.
            log.Write($"The unsaved C# files are not available to the editor: {exception.GetType().Name}.");
        }
    }

    private void Watch(Connection connection)
    {
        connection.Process.EnableRaisingEvents = true;
        connection.Process.Exited += (_, _) => OnExited(connection);
        if (connection.Process.HasExited)
        {
            OnExited(connection);
        }
    }

    private void OnExited(Connection connection)
    {
        int code;
        lock (gate)
        {
            // A stop replaced this connection, or the event came twice. Only the current process is not disposed yet.
            if (connection != current)
            {
                return;
            }

            current = null;
            code = connection.Process.ExitCode;
        }

        connection.End();
        connection.Process.Dispose();
        log.Write($"The TalosStep editor ended with code {code}.");
        if (code != 0)
        {
            Report(Strings.EditorStopped);
        }
    }

    private void Report(string message)
    {
        lock (gate)
        {
            if (isReported)
            {
                return;
            }

            isReported = true;
        }

        Failed?.Invoke(message);
    }

    private sealed class Connection(Process process) : IDuplexPipe
    {
        private readonly CancellationTokenSource source = new();

        public CancellationToken Ended => source.Token;

        public Process Process { get; } = process;

        public PipeReader Input { get; } = PipeReader.Create(process.StandardOutput.BaseStream);

        public PipeWriter Output { get; } = PipeWriter.Create(process.StandardInput.BaseStream);

        public void End() => source.Cancel();
    }
}
