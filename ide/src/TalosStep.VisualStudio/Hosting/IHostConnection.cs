using System;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;

namespace TalosStep.VisualStudio.Hosting;

/// <summary>Owns the helper process: starts it on demand, restarts it within a limit and ends it.</summary>
internal interface IHostConnection : IAsyncDisposable
{
    /// <summary>Returns the current session, starting the helper process when there is none.</summary>
    /// <exception cref="HostUnavailableException">The helper process cannot be used.</exception>
    Task<InitializeResult> ConnectAsync(string solutionFolder, CancellationToken cancellationToken);

    /// <summary>Sends the open documents and then one request, starting the helper process when there is none.</summary>
    /// <exception cref="HostUnavailableException">The helper process cannot be used, or it refused the request.</exception>
    Task<T> InvokeAsync<T>(string solutionFolder, string method, object request, CancellationToken cancellationToken);

    /// <summary>Handles the "Restart TalosStep" action: clears the limit and starts a new process.</summary>
    Task<InitializeResult> RestartAsync(string solutionFolder, CancellationToken cancellationToken);

    /// <summary>Ends the process that this connection started, if any.</summary>
    Task StopAsync();
}
