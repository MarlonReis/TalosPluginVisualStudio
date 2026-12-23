using System;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;

namespace TalosStep.VisualStudio.Hosting;

internal interface IHostLauncher
{
    /// <exception cref="HostStartException">The process did not start correctly.</exception>
    /// <exception cref="HostUnavailableException">The process cannot run on this computer.</exception>
    Task<IHostSession> LaunchAsync(CancellationToken cancellationToken);
}

/// <summary>A running helper process and its connection. Disposing it ends that process only.</summary>
internal interface IHostSession : IAsyncDisposable
{
    bool IsAlive { get; }

    Task<InitializeResult> InitializeAsync(InitializeRequest request, CancellationToken cancellationToken);

    /// <exception cref="HostStartException">The process ended.</exception>
    /// <exception cref="HostUnavailableException">The process refused the request.</exception>
    Task<T> InvokeAsync<T>(string method, object request, CancellationToken cancellationToken);
}
