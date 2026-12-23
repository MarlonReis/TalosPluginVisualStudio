using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.VisualStudio.Activation;

namespace TalosStep.VisualStudio.Hosting;

/// <summary>Calls the helper process for the open solution, also before a project of it uses TalosStep.</summary>
internal sealed class HostService(IHostConnection host, ISolutionReader solutions)
{
    public async Task<T> InvokeAsync<T>(string method, object request, CancellationToken cancellationToken) =>
        await host.InvokeAsync<T>(await FindFolderAsync(cancellationToken).ConfigureAwait(false), method, request, cancellationToken).ConfigureAwait(false);

    /// <summary>The folder of the solution, or the one of the user when no solution is open.</summary>
    public async Task<string> FindFolderAsync(CancellationToken cancellationToken)
    {
        SolutionInfo solution = await solutions.ReadAsync(cancellationToken).ConfigureAwait(false);
        return Path.GetDirectoryName(solution.Path) is { Length: > 0 } folder ? folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }
}
