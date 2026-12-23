using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace TalosStep.Ide.Host;

/// <summary>Waits for one client on a named pipe. It ends with the client or with the parent process.</summary>
internal sealed class PipeServer(IParentProcess parent, TimeSpan connectTimeout, TextWriter log)
{
    /// <summary>Runs one session.</summary>
    /// <param name="pipeName">The pipe. Only the same user can open it.</param>
    /// <param name="serve">Answers the client until it, or the task of the parent process, ends. It returns the exit code.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    public async Task<int> RunAsync(string pipeName, Func<Stream, Task, Task<int>> serve, CancellationToken cancellationToken)
    {
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using NamedPipeServerStream pipe = Pipes.Create(pipeName);
        try
        {
            Task parentExit = parent.WaitForExitAsync(lifetime.Token);
            Task connection = pipe.WaitForConnectionAsync(lifetime.Token);
            Task timeout = Task.Delay(connectTimeout, lifetime.Token);
            Task first = await Task.WhenAny(connection, parentExit, timeout).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (first != connection)
            {
                await log.WriteLineAsync("No client connected. The helper process is ending.").ConfigureAwait(false);
                return ExitCodes.NoClient;
            }

            int code = await serve(pipe, parentExit).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await log.WriteLineAsync("The session ended.").ConfigureAwait(false);
            return code;
        }
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
        }
    }
}
