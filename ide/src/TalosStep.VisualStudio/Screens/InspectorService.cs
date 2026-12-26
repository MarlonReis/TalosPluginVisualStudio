using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Configuration;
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
        await inspector.Connection.InvokeAsync<T>(await host.FindFolderAsync(cancellationToken), method, request, cancellationToken);

    /// <summary>Calls the helper process that reads the code.</summary>
    public Task<T> InvokeHostAsync<T>(string method, object request, CancellationToken cancellationToken) =>
        host.InvokeAsync<T>(method, request, cancellationToken);

    /// <summary>The IDs that the test projects of the solution hide in their evidence.</summary>
    public async Task<MaskList> ListMasksAsync(CancellationToken cancellationToken)
    {
        List<MaskList> found = [];
        foreach (string project in await shell.ListTestProjectsAsync(cancellationToken))
        {
            found.Add(await host.InvokeAsync<MaskList>(ProtocolInfo.ListMasksMethod, new FileRequest { Path = project }, cancellationToken));
        }

        return new MaskList([.. found.SelectMany(list => list.Ids).Distinct(StringComparer.Ordinal)], found.All(list => list.IsCertain));
    }

    /// <summary>The process names of the applications that the test projects of the solution start.</summary>
    public async Task<IReadOnlyList<string>> ListApplicationsAsync(CancellationToken cancellationToken)
    {
        List<string> found = [];
        foreach (string project in await shell.ListTestProjectsAsync(cancellationToken))
        {
            ReadSettingsRequest request = new() { Path = Path.Combine(Path.GetDirectoryName(project)!, SettingsFinder.FileName) };
            SettingsResult settings = await host.InvokeAsync<SettingsResult>(ProtocolInfo.ReadSettingsMethod, request, cancellationToken);
            string? application = settings.Settings.FirstOrDefault(item => item.Name == "application")?.Value;
            if (application is not null)
            {
                found.Add(Path.GetFileNameWithoutExtension(application.Split('\\', '/')[^1]));
            }
        }

        return found;
    }

    /// <summary>Starts the inspector again after it failed too many times.</summary>
    public async Task RestartAsync(CancellationToken cancellationToken) =>
        await inspector.Connection.RestartAsync(await host.FindFolderAsync(cancellationToken), cancellationToken);
}
