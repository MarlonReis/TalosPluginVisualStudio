using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Screens;

/// <summary>
/// Talks to the inspector, which is a process of its own. An application that hangs can only take that process with it.
/// </summary>
internal sealed class InspectorService(InspectorHost inspector, HostService host, IShell shell)
{
    /// <summary>Calls the inspector. It starts with the first call.</summary>
    public async Task<T> InvokeAsync<T>(string method, object request, CancellationToken cancellationToken) =>
        await inspector.Connection.InvokeAsync<T>(await host.FindFolderAsync(cancellationToken).ConfigureAwait(false), method, request, cancellationToken)
            .ConfigureAwait(false);

    /// <summary>Calls the helper process that reads the code.</summary>
    public Task<T> InvokeHostAsync<T>(string method, object request, CancellationToken cancellationToken) =>
        host.InvokeAsync<T>(method, request, cancellationToken);

    /// <summary>The IDs that the test projects of the solution hide in their evidence.</summary>
    public async Task<MaskList> ListMasksAsync(CancellationToken cancellationToken)
    {
        List<MaskList> found = [];
        foreach (string project in await shell.ListTestProjectsAsync(cancellationToken).ConfigureAwait(false))
        {
            found.Add(await host.InvokeAsync<MaskList>(ProtocolInfo.ListMasksMethod, new FileRequest { Path = project }, cancellationToken).ConfigureAwait(false));
        }

        return new MaskList([.. found.SelectMany(list => list.Ids).Distinct(StringComparer.Ordinal)], found.All(list => list.IsCertain));
    }

    /// <summary>Starts the inspector again after it failed too many times.</summary>
    public async Task RestartAsync(CancellationToken cancellationToken) =>
        await inspector.Connection.RestartAsync(await host.FindFolderAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
}
